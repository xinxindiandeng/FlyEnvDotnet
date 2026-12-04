using System.Globalization;
using System.Net.Http;
using Avalonia.Threading;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Sites;
using FlyEnv.Hosts.Desktop;
using FlyEnv.Ui.Composition;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Shots;

/// <summary>
/// 「界面全流程」模式（--flow）：用界面**自己的命令**把 nginx → php → mysql → phpMyAdmin 真跑一遍，
/// 再把**其他站点形态**（静态 / PHP / 伪静态 / 反向代理 / HTTPS 自签）在同一条 nginx 上跑一遍。
///
/// 为什么不用 CLI 跑：CLI 走的是同一批协调器，但绕过了 ViewModel 这一层——
/// 而 ViewModel 里恰恰有「版本怎么选、状态文案怎么给、建站参数从哪来」这些只有界面才有的逻辑。
/// 本模式刻意只调按钮绑定的那几个命令（<see cref="ModuleItem.StartCommand"/> /
/// <see cref="PhpMyAdminViewModel.CreateSiteCommand"/> / <see cref="SiteManagementViewModel.SaveCommand"/>），
/// 失败点即用户点下去会遇到的失败点。
///
/// 为什么必须在一个进程里跑完：服务是子进程，工具退出后整棵进程树会被回收，
/// 跨命令无法"启动→下条命令再访问"。所以安装、启动、建站、HTTP 断言、停止全部串在一次执行内。
///
/// 不写 hosts（SkipHosts=true）：写 hosts 需要管理员权限，而这里要验的是
/// 「nginx 是否真的把请求转发给了对的 upstream、php 是否真的连得上 mysql」，
/// 用 Host 头直连 127.0.0.1 就能验到，不必依赖系统级副作用。
///
/// 最后一步是**状态轨迹审计**：整场只允许出现 Running / Stopped，
/// 出现 Crashed 就说明「主动停止被当成崩溃」（2026-12-04 实测过这个错序，已修）。
/// </summary>
internal static partial class Program
{
    // 钉版本：证据要可复现。取不到钉的版本时退化为该模块最新版（并在报告里写明）。
    private const string PinnedNginx = "1.28.3";
    private const string PinnedPhp = "8.3.37";
    private const string PinnedMysql = "8.0.46";

    private const string PmaDomain = "phpmyadmin.test";

    private static int Flow(ShellContext context, DesktopBootstrapper bootstrapper, string outDir)
    {
        var rows = new List<(string Step, bool Ok, string Detail)>();
        var failures = new List<string>();

        void Record(string step, bool ok, string detail)
        {
            rows.Add((step, ok, detail));
            if (!ok)
                failures.Add($"{step} :: {detail}");
            Console.WriteLine($"{(ok ? "[ OK ]" : "[FAIL]")} {step} — {detail}");
        }

        // 状态轨迹收集：全程只该出现 Running/Stopped。订阅在**任何启停之前**，
        // 否则会漏掉第一条 Running，审计就失去意义。
        var timeline = new List<ServiceStatusChanged>();
        bootstrapper.Events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            lock (timeline)
                timeline.Add(e);
            return Task.CompletedTask;
        });

        // ⓪ 启动宿主组合根：平台档案索引、运行态对账、监控/看门狗循环都在 StartAsync 里装载。
        //    不调它的话，启停会以「缺少平台档案」失败——那是**工具没初始化**，不是产品缺陷，
        //    所以这里必须走真实宿主的启动序列，而不是在工具里另拼一份依赖。
        try
        {
            var started = Await(bootstrapper.StartAsync(CancellationToken.None), 120, "启动宿主组合根");
            if (!started)
            {
                Record("启动宿主", false, "已有实例占用单实例锁（Global\\FlyEnv.Desktop）");
                return Finish(rows, failures, outDir);
            }
            Record("启动宿主", true, "平台档案已加载，运行态对账已执行");

            // ① 包安装（UI 包管理页所用的同一个 PackageManager 服务）。
            var flags = new (ModuleFlag Flag, string Pinned)[]
            {
                (ModuleFlags.Nginx, PinnedNginx),
                (ModuleFlags.Php, PinnedPhp),
                (ModuleFlags.Mysql, PinnedMysql),
                (new ModuleFlag(PackageConventions.PhpMyAdminPackage), string.Empty),
            };

            foreach (var (flag, pinned) in flags)
            {
                Console.WriteLine($"… 安装 {flag.Name}（已装则跳过）");
                var (ok, detail) = EnsureInstalled(context, flag, pinned);
                Record($"安装 {flag.Name}", ok, detail);
                if (!ok)
                    return Finish(rows, failures, outDir);
            }

            // ② 启动三个服务（走模块页/侧栏开关绑定的同一个命令）。
            foreach (var flag in new[] { ModuleFlags.Nginx, ModuleFlags.Php, ModuleFlags.Mysql })
            {
                Console.WriteLine($"… 启动 {flag.Name}");
                var (ok, detail) = StartModule(context, bootstrapper, flag);
                Record($"启动 {flag.Name}", ok, detail);
                if (!ok)
                    return Finish(rows, failures, outDir);
            }

            // ③ phpMyAdmin 建站（走 phpMyAdmin 页的两个按钮）。
            var (pmaOk, pmaDetail, pmaRoot) = CreatePhpMyAdminSite(context);
            Record("建 phpMyAdmin 站点", pmaOk, pmaDetail);
            if (!pmaOk)
                return Finish(rows, failures, outDir);

            // ④ HTTP 断言：nginx → php-cgi → phpMyAdmin 页面真的出来了。
            var (pageOk, pageDetail) = ProbeHttp(80, "/", PmaDomain,
                body => body.Contains("phpMyAdmin", StringComparison.OrdinalIgnoreCase),
                "GET / 应返回 phpMyAdmin 登录页");
            Record("nginx→php→phpMyAdmin", pageOk, pageDetail);

            // ⑤ HTTP 断言：PHP 进程能否真的连上 MySQL（这是「这条线」最容易断的一环）。
            var (dbOk, dbDetail) = ProbeMysqlFromPhp(pmaRoot, 80, PmaDomain);
            Record("php→mysql 连接", dbOk, dbDetail);

            // ⑥ 其他站点形态：同一台 nginx 上换着形态跑（这才是"其他项目"）。
            var runPath = bootstrapper.Paths.RunPath;
            RunOtherSiteShapes(context, runPath, Record);

            // ⑦ 站点列表回读：建站结果真的进了界面列表（不是只写进了磁盘）。
            var expected = 6; // phpMyAdmin + 静态 + PHP + 伪静态 + 反代 + HTTPS
            context.Sites.RefreshCommand.Execute(null);
            Record("站点列表回读", context.Sites.Sites.Count == expected,
                $"界面列出 {context.Sites.Sites.Count} 个站点（期望 {expected}）："
                + string.Join("、", context.Sites.Sites.Select(s => $"{s.Name}:{s.Port}")));

            // ⑧ 停止服务（同样走界面命令），验证停止路径。
            foreach (var flag in new[] { ModuleFlags.Mysql, ModuleFlags.Php, ModuleFlags.Nginx })
            {
                var (ok, detail) = StopModule(context, bootstrapper, flag);
                Record($"停止 {flag.Name}", ok, detail);
            }

            // ⑨ 状态轨迹审计：主动停止不得被当成崩溃。
            AuditTimeline(timeline, Record);

            return Finish(rows, failures, outDir);
        }
        catch (Exception ex)
        {
            Record("流程异常", false, $"{ex.GetType().Name}: {ex.Message}");
            return Finish(rows, failures, outDir);
        }
        finally
        {
            // 关停宿主：不关会留下单实例锁与后台循环，下一次运行直接撞锁。
            try
            {
                Await(bootstrapper.ShutdownAsync(), 90, "关停宿主");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[warn] 关停宿主失败：{ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    // ---- 其他站点形态（静态 / PHP / 伪静态 / 反代 / HTTPS） ----

    /// <summary>
    /// 用同一条 nginx 依次跑五种站点形态，每种都落到一次真实 HTTP 请求上。
    /// 端口刻意错开（8081…8085），一是避免与 phpMyAdmin 站点（80）抢，
    /// 二是"换了端口还能通"本身就证明 vhost 的 listen 真的生效了（而不是碰巧命中了默认 server）。
    /// </summary>
    private static void RunOtherSiteShapes(
        ShellContext context, string runPath, Action<string, bool, string> record)
    {
        // ① 静态站：最朴素的形态，验 root/index 与监听端口。
        var staticRoot = SiteRoot(runPath, "static");
        File.WriteAllText(Path.Combine(staticRoot, "index.html"), "<h1>FLOW_STATIC_OK</h1>");
        var (s1, d1) = CreateSiteViaForm(context, "static.test", staticRoot, "static", 8081, useSsl: false);
        record("静态站 建站", s1, d1);
        var (s2, d2) = ProbeHttp(8081, "/", "static.test",
            b => b.Contains("FLOW_STATIC_OK", StringComparison.Ordinal), "GET / 静态页");
        record("静态站 HTTP", s2, d2);

        // ② PHP 站：验 fastcgi_pass 在这条 vhost 上真的通了（不是只有 phpMyAdmin 那一条通）。
        var phpRoot = SiteRoot(runPath, "php");
        File.WriteAllText(Path.Combine(phpRoot, "index.php"), "<?php echo 'FLOW_PHP_OK:' . PHP_VERSION;");
        var (s3, d3) = CreateSiteViaForm(context, "php.test", phpRoot, "php", 8082, useSsl: false);
        record("PHP 站 建站", s3, d3);
        var (s4, d4) = ProbeHttp(8082, "/", "php.test",
            b => b.Contains("FLOW_PHP_OK:", StringComparison.Ordinal), "GET / PHP 页");
        record("PHP 站 HTTP", s4, d4);
        var (s5, d5) = ProbeMysqlFromPhp(phpRoot, 8082, "php.test");
        record("PHP 站 mysqli", s5, d5);

        // ③ 伪静态站：验 rewrite include 真被 nginx 读到（相对路径写法会让 nginx -t 直接失败，
        //    所以这条用例同时是"include 路径必须绝对"的端到端证据）。
        //    表单没有 rewrite 字段（那是高级配置），这里走协调器的同一个建站入口。
        var rewriteRoot = SiteRoot(runPath, "rewrite");
        File.WriteAllText(Path.Combine(rewriteRoot, "index.php"),
            "<?php echo 'FLOW_REWRITE_OK:' . $_SERVER['REQUEST_URI'];");
        var (s6, d6) = CreateSiteWithSpec(context, new SiteSpec
        {
            Name = "rewrite.test", Root = rewriteRoot, Type = "php", Port = 8083,
            Rewrite = "location / { try_files $uri $uri/ /index.php?$query_string; }",
        });
        record("伪静态站 建站", s6, d6);
        var (s7, d7) = ProbeHttp(8083, "/news/42", "rewrite.test",
            b => b.Contains("FLOW_REWRITE_OK:/news/42", StringComparison.Ordinal),
            "GET /news/42 应被 rewrite 到 index.php");
        record("伪静态站 HTTP", s7, d7);

        // ④ 反向代理站：location ^~ /static/ → 上游就是上一步的静态站。
        //    断言拿到静态站的内容，才算"请求真的被转发出去了"（只断 200 不够：默认页也是 200）。
        //    注意 Url 末尾那个 "/"：nginx 的 proxy_pass **带 URI** 时才会把匹配到的 location 前缀
        //    替换成该 URI，从而把 /static/ 映射成上游的 /。不带斜杠则原样转发 /static/，
        //    上游静态站没有 static/ 目录 → 404（本次实测踩到：404 是我这条用例写错，不是渲染器错）。
        var proxyRoot = SiteRoot(runPath, "proxy");
        File.WriteAllText(Path.Combine(proxyRoot, "index.html"), "<h1>FLOW_PROXY_LOCAL</h1>");
        var (s8, d8) = CreateSiteWithSpec(context, new SiteSpec
        {
            Name = "proxy.test", Root = proxyRoot, Type = "static", Port = 8084,
            ReverseProxy = [new ReverseProxyRule { Path = "/static/", Url = "http://127.0.0.1:8081/" }],
        });
        record("反代站 建站", s8, d8);
        var (s9, d9) = ProbeHttp(8084, "/static/", "proxy.test",
            b => b.Contains("FLOW_STATIC_OK", StringComparison.Ordinal),
            "GET /static/ 应被代理到 8081 的静态站");
        record("反代站 HTTP", s9, d9);

        // ⑤ HTTPS 自签站：验证书签发 + 双 server 块（80 跳 301 → 443 服务）。
        var sslRoot = SiteRoot(runPath, "ssl");
        File.WriteAllText(Path.Combine(sslRoot, "index.html"), "<h1>FLOW_SSL_OK</h1>");
        var (s10, d10) = CreateSiteViaForm(context, "ssl.test", sslRoot, "static", 8085, useSsl: true);
        record("HTTPS 站 建站", s10, d10);
        var (s11, d11) = ProbeRedirect(8085, "ssl.test", "https://ssl.test");
        record("HTTPS 站 跳转", s11, d11);
        var (s12, d12) = ProbeHttps(443, "/", "ssl.test",
            b => b.Contains("FLOW_SSL_OK", StringComparison.Ordinal), "GET https://ssl.test/");
        record("HTTPS 站 握手", s12, d12);
    }

    /// <summary>站点根目录：放在运行目录下（纯 ASCII），并确保存在（建站校验要求目录已存在）。</summary>
    private static string SiteRoot(string runPath, string name)
    {
        var dir = Path.Combine(runPath, "flow-sites", name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    // 走「站点」页表单（Name/Root/Type/Port/SSL 五个控件）建站——与用户手点完全同一条路径。
    private static (bool Ok, string Detail) CreateSiteViaForm(
        ShellContext context, string name, string root, string type, int port, bool useSsl)
    {
        var vm = context.Sites;
        vm.Name = name;
        vm.Root = root;
        vm.SiteType = type;
        vm.Port = port;
        vm.UseSsl = useSsl;
        vm.SkipHosts = true;

        Await(vm.SaveCommand.ExecuteAsync(null), 180, $"创建站点 {name}");

        var site = context.SiteCoordinator?.FindSite(name);
        return site is null
            ? (false, "站点未落库；界面文案：" + vm.StatusText)
            : (true, $"{name} → {site.Root}（{site.Type}，端口 {site.Port}，SSL={site.Ssl.UseSsl}）；界面文案：{vm.StatusText}");
    }

    // 表单没有的字段（rewrite / 反向代理）走协调器的同一个建站入口——同一套校验、同一套落盘。
    private static (bool Ok, string Detail) CreateSiteWithSpec(ShellContext context, SiteSpec spec)
    {
        var coordinator = context.SiteCoordinator;
        if (coordinator is null)
            return (false, "组合根未提供 SiteCoordinator（无建站能力）");

        var result = Await(coordinator.CreateSiteAsync(spec, CancellationToken.None, skipHosts: true),
            180, $"创建站点 {spec.Name}");
        if (!result.Succeeded)
            return (false, result.Error?.Message ?? "建站失败（无错误信息）");

        var site = coordinator.FindSite(spec.Name);
        return site is null
            ? (false, "建站返回成功但站点未落库")
            : (true, $"{spec.Name} → {site.Root}（{site.Type}，端口 {site.Port}）");
    }

    // ---- 各步骤 ----

    // 已装则跳过；未装则「拉在线版本 → 挑钉住版本 → 安装」。返回 (是否可继续, 说明)。
    private static (bool Ok, string Detail) EnsureInstalled(ShellContext context, ModuleFlag flag, string pinned)
    {
        var installed = Await(context.PackageManager.ListAsync(flag, CancellationToken.None), 60, $"列出 {flag.Name} 已装包")
            .Where(e => e.State == PackageState.Installed)
            .Select(e => e.Identity.Version)
            .ToArray();
        if (installed.Length > 0)
            return (true, "已安装 " + string.Join(", ", installed));

        var versions = Await(context.PackageManager.FetchVersionsAsync(flag, context.Platform, CancellationToken.None),
            180, $"拉取 {flag.Name} 在线版本");
        if (versions.Count == 0)
            return (false, "在线源没有可用版本");

        var pick = versions.FirstOrDefault(v => string.Equals(v.Version, pinned, StringComparison.Ordinal))
                   ?? versions[0];

        var result = Await(
            context.PackageManager.InstallAsync(pick, flag, context.Platform, null, CancellationToken.None),
            3600, $"安装 {flag.Name} {pick.Version}");

        return result.Succeeded
            ? (true, $"已安装 {pick.Version} → {result.ExtractDir}")
            : (false, result.Error ?? "安装失败（无错误信息）");
    }

    // 走模块项的启动命令（侧栏开关 / 模块页「启动」按钮绑定的就是它），
    // 结论以「协调器里是否真有运行态」为准，而不是只看状态文案。
    private static (bool Ok, string Detail) StartModule(ShellContext context, DesktopBootstrapper bootstrapper, ModuleFlag flag)
    {
        var item = FindItem(context, flag);
        if (item is null)
            return (false, "侧栏里没有这个模块项");

        Await(item.RefreshStateCommand.ExecuteAsync(null), 60, $"刷新 {flag.Name} 状态");
        Await(item.StartCommand.ExecuteAsync(null), 300, $"启动 {flag.Name}");

        var runtime = bootstrapper.Lifecycle.GetRuntimeState(flag);
        var detail = runtime is null
            ? $"未运行；界面文案：{item.StatusText}"
            : $"pid={runtime.Pid} v{runtime.Version}；界面文案：{item.StatusText}";
        return (runtime is not null, detail);
    }

    private static (bool Ok, string Detail) StopModule(ShellContext context, DesktopBootstrapper bootstrapper, ModuleFlag flag)
    {
        var item = FindItem(context, flag);
        if (item is null)
            return (false, "侧栏里没有这个模块项");

        Await(item.StopCommand.ExecuteAsync(null), 300, $"停止 {flag.Name}");
        var runtime = bootstrapper.Lifecycle.GetRuntimeState(flag);
        return (runtime is null, runtime is null ? $"已停止；界面文案：{item.StatusText}" : "停止后仍有运行态登记");
    }

    private static ModuleItem? FindItem(ShellContext context, ModuleFlag flag)
        => context.Vm.AllItems.FirstOrDefault(i => i.Descriptor.Flag == flag);

    // 走 phpMyAdmin 页的两个命令：安装（若缺）→ 建站。返回站点根目录供后续探针使用。
    private static (bool Ok, string Detail, string SiteRoot) CreatePhpMyAdminSite(ShellContext context)
    {
        var coordinator = context.SiteCoordinator;
        if (coordinator is null)
            return (false, "组合根未提供 SiteCoordinator（无建站能力）", string.Empty);

        var vm = new PhpMyAdminViewModel(context.PackageManager, new SiteCoordinatorSiteCreator(coordinator), context.Platform);

        Await(vm.RefreshCommand.ExecuteAsync(null), 60, "刷新 phpMyAdmin 页");
        if (!vm.HasInstalled)
        {
            Await(vm.InstallCommand.ExecuteAsync(null), 900, "安装 phpMyAdmin");
            Await(vm.RefreshCommand.ExecuteAsync(null), 60, "安装后刷新 phpMyAdmin 页");
        }
        if (!vm.HasInstalled)
            return (false, "安装后仍无已装版本：" + vm.StatusText, string.Empty);
        if (!vm.HasPhp)
            return (false, "没有已安装的 PHP 版本，无法建站", string.Empty);

        // 页面上的三个输入：域名 / 端口 / 是否写 hosts。这里刻意用页面默认值 + SkipHosts。
        vm.Domain = PmaDomain;
        vm.SkipHosts = true;

        Await(vm.CreateSiteCommand.ExecuteAsync(null), 300, "创建 phpMyAdmin 站点");

        // 站点根从协调器落库结果读，而不是从 VM 的 internal 字段读：
        // 断言的应该是「站点真的建成了、根目录是什么」，而不是界面内部的中间态。
        var site = coordinator.FindSite(PmaDomain);
        var siteRoot = site?.Root ?? string.Empty;
        return (site is not null,
            site is not null ? $"{PmaDomain} → {siteRoot}；界面文案：{vm.StatusText}"
                : "站点未落库；界面文案：" + vm.StatusText,
            siteRoot);
    }

    // ---- HTTP 探针 ----

    // GET 一个路径（用 Host 头命中 vhost，不依赖 hosts 文件），由 body 断言判成败。
    private static (bool Ok, string Detail) ProbeHttp(
        int port, string path, string host, Func<string, bool> bodyOk, string what)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{path}");
        request.Headers.Host = host;

        try
        {
            using var response = Await(http.SendAsync(request), 40, what);
            var body = Await(response.Content.ReadAsStringAsync(), 40, what + "（读 body）");
            var code = (int)response.StatusCode;
            var ok = code == 200 && bodyOk(body);
            return (ok, $"HTTP {code}，{body.Length} 字节" + (ok ? string.Empty : "，内容不符合预期"));
        }
        catch (Exception ex)
        {
            return (false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    // 断言 80 端口上的 server 块给出 301 到 https（SSL 站点的跳转块）。
    private static (bool Ok, string Detail) ProbeRedirect(int port, string host, string expectedPrefix)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/");
        request.Headers.Host = host;

        try
        {
            using var response = Await(http.SendAsync(request), 40, "GET 明文端口（应 301 到 https）");
            var code = (int)response.StatusCode;
            var location = response.Headers.Location?.ToString() ?? string.Empty;
            var ok = code == 301 && location.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
            return (ok, $"HTTP {code}，Location={location}");
        }
        catch (Exception ex)
        {
            return (false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    // HTTPS 探针：自签证书本来就不会被系统信任，这里要验的是
    // 「nginx 用签发的那张证书把 TLS 握手做起来了、站点能服务」，顺带记下证书主题做证据。
    private static (bool Ok, string Detail) ProbeHttps(
        int port, string path, string host, Func<string, bool> bodyOk, string what)
    {
        string? subject = null;
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                subject = cert?.Subject;
                return true;
            },
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://127.0.0.1:{port}{path}");
        request.Headers.Host = host;

        try
        {
            using var response = Await(http.SendAsync(request), 40, what);
            var body = Await(response.Content.ReadAsStringAsync(), 40, what + "（读 body）");
            var code = (int)response.StatusCode;
            var ok = code == 200 && bodyOk(body) && (subject?.Contains(host, StringComparison.OrdinalIgnoreCase) ?? false);
            return (ok, $"HTTP {code}，{body.Length} 字节，证书主题 {subject ?? "(无)"}");
        }
        catch (Exception ex)
        {
            return (false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    // 在站点根目录临时落一个探针页，验证 php-cgi 能否用 mysqli 连上 mysql；跑完即删。
    private static (bool Ok, string Detail) ProbeMysqlFromPhp(string siteRoot, int port, string host)
    {
        if (string.IsNullOrEmpty(siteRoot) || !Directory.Exists(siteRoot))
            return (false, "站点根目录不可用，跳过连接探针");

        var probePath = Path.Combine(siteRoot, "__flyenv_flow_probe.php");
        // 只读探针：查一次版本号就退出，不建库不写表。
        var php = """
                  <?php
                  $m = @new mysqli('127.0.0.1', 'root', 'root', '', 3306);
                  if ($m->connect_errno) { echo 'PROBE_FAIL:' . $m->connect_error; exit; }
                  $r = $m->query('select version() as v');
                  $row = $r->fetch_assoc();
                  echo 'PROBE_OK:' . $row['v'];
                  """;

        try
        {
            File.WriteAllText(probePath, php);
            return ProbeHttp(port, "/__flyenv_flow_probe.php", host,
                body => body.Contains("PROBE_OK:", StringComparison.Ordinal),
                $"GET 探针页（php→mysql，{host}:{port}）");
        }
        finally
        {
            try { if (File.Exists(probePath)) File.Delete(probePath); }
            catch (IOException) { /* 删除失败不影响结论，下次建站会覆盖 */ }
        }
    }

    // ---- 报告与调度 ----

    // 状态轨迹审计：整场只允许 Running / Stopped。出现 Crashed 说明「主动停止被当成崩溃」。
    private static void AuditTimeline(List<ServiceStatusChanged> timeline, Action<string, bool, string> record)
    {
        ServiceStatusChanged[] snapshot;
        lock (timeline)
            snapshot = timeline.ToArray();

        var crashed = snapshot.Where(e => e.State == ServiceRunState.Crashed).ToArray();
        foreach (var group in snapshot.GroupBy(e => e.Flag.Name).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var path = string.Join("→", group.Select(e => e.State.ToString()));
            record($"状态轨迹 {group.Key}", !group.Any(e => e.State == ServiceRunState.Crashed), path);
        }
        record("无崩溃态广播", crashed.Length == 0,
            crashed.Length == 0
                ? "全程未出现 Crashed（主动停止只广播 Stopped）"
                : "出现 Crashed：" + string.Join("、", crashed.Select(e => e.Flag.Name)));
    }

    private static int Finish(List<(string Step, bool Ok, string Detail)> rows, List<string> failures, string outDir)
    {
        var dir = Path.GetFullPath(Path.Combine(outDir, "..", "flow"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "-ui-flow.md");

        var text = new System.Text.StringBuilder();
        text.AppendLine("# 界面全流程验证（nginx → php → mysql → phpMyAdmin + 五种站点形态）").AppendLine();
        text.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"- 结论：{(failures.Count == 0 ? "全部通过" : $"{failures.Count} 项失败")}");
        text.AppendLine();
        text.AppendLine("| 步骤 | 结论 | 说明 |");
        text.AppendLine("| :--- | :--- | :--- |");
        foreach (var (step, ok, detail) in rows)
            text.AppendLine($"| {step} | {(ok ? "OK" : "**FAIL**")} | {detail.Replace("|", "\\|")} |");
        File.WriteAllText(path, text.ToString());

        Console.WriteLine();
        Console.WriteLine(failures.Count == 0
            ? $"全部通过（{rows.Count} 步）。报告：{path}"
            : $"{failures.Count} 项失败：{string.Join("; ", failures)}");
        Console.WriteLine($"报告：{path}");
        return failures.Count == 0 ? 0 : 1;
    }

    // 在 UI 线程上等待一个 Task：异步命令的续体排在这条队列上，只 await 不抽队列会死锁。
    private static void Await(Task task, int timeoutSeconds, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
        Dispatcher.UIThread.RunJobs();
        if (!task.IsCompleted)
            throw new TimeoutException($"{what} 超时（{timeoutSeconds}s）");
        task.GetAwaiter().GetResult();
    }

    private static T Await<T>(Task<T> task, int timeoutSeconds, string what)
    {
        Await((Task)task, timeoutSeconds, what);
        return task.GetAwaiter().GetResult();
    }
}
