using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Events;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Sites;
using FlyEnv.Modules.Contributions;
using Serilog;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 站点协调器测试（P3 验收清单 5：demo.test 创建→hosts(备份)→conf→删除还原）。
/// 场景：
/// 1. 创建 → hosts 行 + conf 落盘 + 持久化 + 广播 + 审计（nginx 未运行→-t/reload 降级跳过）
/// 2. hosts 幂等：重复创建不产生重复行
/// 3. 根目录不存在 → Fail(rootMissing)
/// 4. 同端口不同域名 → 允许（nginx 按 server_name 区分）
/// 5. autoSsl → 自签证书落盘 + conf 含 ssl 行
/// 6. nginx 运行中 → -t + reload 真实调用；-t 失败 → conf 回滚
/// 7. 删除 → hosts/conf/store 还原 + 广播 created=false
/// 8. 删除不存在 → Fail(notFound)
/// </summary>
public class SiteCoordinatorTests
{
    /// <summary>
    /// 轮询等待站点事件到达（EventBus 的订阅循环异步消费，PublishSiteChangedAsync 返回
    /// **不代表**订阅者已收到）。CI 实测：Linux runner 上删站/改名用例偶发红，
    /// 失败信息都是「SiteChanged 集合为空」——断言跑在事件前面，不是产品没广播。
    /// 与 LifecycleCoordinatorTests.WaitForEventAsync 同一手法：超时放行，由调用方断言给精确信息。
    /// </summary>
    private static async Task WaitForSiteEventAsync(
        SiteFixture fx, Func<SiteChanged, bool> match, int timeoutMs = 5000)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (System.Environment.TickCount64 < deadline)
        {
            if (fx.Events.OfType<SiteChanged>().Any(match))
                return;
            await Task.Delay(20);
        }
    }

    /// <summary>创建 demo.test 全流程（验收清单 5 前半）。</summary>
    [Fact(DisplayName = "创建 demo.test → hosts+conf+持久化+广播+审计")]
    public async Task CreateSite_FullFlow_WritesHostsConfStoreEvent()
    {
        var fx = await SiteFixture.BuildAsync();
        var site = fx.MakeSite("demo.test");
        try
        {
            var result = await fx.Sites.CreateSiteAsync(site, CancellationToken.None);

            // 成功 + hosts 写入（含标记块）+ conf 落盘 + 持久化 + 广播 + 审计。
            result.Succeeded.Should().BeTrue();
            var hosts = await File.ReadAllTextAsync(fx.HostsPath);
            hosts.Should().Contain("127.0.0.1 demo.test");
            hosts.Should().Contain("::1 demo.test");
            hosts.Should().Contain(HostsFileService.BeginMarker);
            File.Exists(fx.ConfPath("demo.test")).Should().BeTrue();
            var conf = await File.ReadAllTextAsync(fx.ConfPath("demo.test"));
            conf.Should().Contain("server_name demo.test;").And.Contain("listen 80;");
            fx.Sites.FindSite("demo.test").Should().NotBeNull();
            await WaitForSiteEventAsync(fx, s => s.Name == "demo.test" && s.Created);
            fx.Events.OfType<SiteChanged>().Should().ContainSingle(s => s.Name == "demo.test" && s.Created);
            (await File.ReadAllTextAsync(fx.AuditPath)).Should().Contain("CreateSite");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>hosts 幂等：重复创建同站不产生重复行（A15 步骤②）。</summary>
    [Fact(DisplayName = "重复创建 → hosts 幂等（IPv4+IPv6 各一行）")]
    public async Task CreateSite_Twice_HostsIdempotent()
    {
        var fx = await SiteFixture.BuildAsync();
        try
        {
            await fx.Sites.CreateSiteAsync(fx.MakeSite("demo.test"), CancellationToken.None);
            await fx.Sites.CreateSiteAsync(fx.MakeSite("demo.test"), CancellationToken.None);

            var lines = await File.ReadAllLinesAsync(fx.HostsPath);
            lines.Count(l => l.Contains("demo.test")).Should().Be(2,
                "每个域名写 127.0.0.1 与 ::1 两行；重复创建不得翻倍");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>根目录不存在 → Fail(rootMissing)（A15 步骤① PathGuard）。</summary>
    [Fact(DisplayName = "根目录不存在 → Fail(rootMissing)")]
    public async Task CreateSite_RootMissing_Fails()
    {
        var fx = await SiteFixture.BuildAsync();
        var site = fx.MakeSite("ghost.test") with { Root = Path.Combine(fx.Root, "no-such-dir") };
        try
        {
            var result = await fx.Sites.CreateSiteAsync(site, CancellationToken.None);
            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.site.rootMissing");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 同端口不同域名 → 允许：nginx 用 server_name（SNI）在同一个 80/443 上区分站点，
    /// 这是 FlyEnv 的常规用法（所有站点都用 80 不需要改端口）。
    /// </summary>
    [Fact(DisplayName = "同端口不同域名 → 允许（server_name 区分）")]
    public async Task CreateSite_SamePort_DifferentName_Allowed()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.Sites.CreateSiteAsync(fx.MakeSite("a.test") with { Port = 80 }, CancellationToken.None);
        try
        {
            var result = await fx.Sites.CreateSiteAsync(fx.MakeSite("b.test") with { Port = 80 }, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            File.Exists(fx.ConfPath("b.test")).Should().BeTrue();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 非 SSL 站点不占用默认 443：它根本没监听 SslPort，创建/更新 SSL 站点不应被它挡住。
    /// （2026-12-04 E2E 实测：demo.test SSL + pma.test 普通站点在默认 443 上误报冲突。）
    /// </summary>
    [Fact(DisplayName = "非 SSL 站点不占用默认 443 → SSL 站点可创建")]
    public async Task CreateSite_NonSslDoesNotReserveSslPort()
    {
        var fx = await SiteFixture.BuildAsync();
        try
        {
            var plain = await fx.Sites.CreateSiteAsync(fx.MakeSite("plain.test"), CancellationToken.None);
            plain.Succeeded.Should().BeTrue();

            var ssl = fx.MakeSite("ssl.test") with
            {
                Port = 8080, // 避开 plain.test 的 HTTP 80，只考 SSL 端口是否被误占
                Ssl = new SiteSsl { UseSsl = true, AutoSsl = true },
            };
            var result = await fx.Sites.CreateSiteAsync(ssl, CancellationToken.None);

            result.Succeeded.Should().BeTrue("普通站点没监听 443，SSL 站点应能拿到默认 SSL 端口");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>autoSsl → 自签证书落盘 + conf 含 ssl_certificate（A15 步骤③）。</summary>
    [Fact(DisplayName = "autoSsl → 证书落盘 + conf 含 ssl 行")]
    public async Task CreateSite_AutoSsl_IssuesCertAndRendersSsl()
    {
        var fx = await SiteFixture.BuildAsync();
        var site = fx.MakeSite("ssl.test") with
        {
            Ssl = new SiteSsl { UseSsl = true, AutoSsl = true },
        };
        try
        {
            var result = await fx.Sites.CreateSiteAsync(site, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            File.Exists(Path.Combine(fx.VhostRoot, "ssl", "ssl.test.pem")).Should().BeTrue();
            File.Exists(Path.Combine(fx.VhostRoot, "ssl", "ssl.test.key")).Should().BeTrue();
            var conf = await File.ReadAllTextAsync(fx.ConfPath("ssl.test"));
            conf.Should().Contain("listen 443 ssl;").And.Contain("ssl_certificate");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>nginx 运行中 → -t 与 reload 真实调用（A15 步骤⑤）。</summary>
    [Fact(DisplayName = "nginx 运行中 → -t + reload 调用（bin 渲染自运行态）")]
    public async Task CreateSite_ServerRunning_RunsTestAndReload()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        try
        {
            var result = await fx.Sites.CreateSiteAsync(fx.MakeSite("demo.test"), CancellationToken.None);

            // -t + reload 两次 RunAsync；命令 = nginx bin（渲染自档案+运行态安装根）。
            result.Succeeded.Should().BeTrue();
            fx.Executor.RunCount.Should().BeGreaterThanOrEqualTo(2);
            fx.Executor.LastRunRequest!.FileName.Should().Contain("nginx");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>nginx -t 失败 → conf 回滚删除 + Fail(confTestFailed)（A15 步骤⑤）。</summary>
    [Fact(DisplayName = "conf 校验失败 → 回滚 conf + Fail(confTestFailed)")]
    public async Task CreateSite_ConfTestFails_RollsBackConf()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        fx.Executor.RunExitCode = 1; // 模拟 nginx -t 校验失败
        try
        {
            var result = await fx.Sites.CreateSiteAsync(fx.MakeSite("bad.test"), CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.site.confTestFailed");
            File.Exists(fx.ConfPath("bad.test")).Should().BeFalse("校验失败须回滚 conf");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>删除站点 → hosts/conf/store 还原 + 广播 created=false（验收清单 5 后半）。</summary>
    [Fact(DisplayName = "删除 demo.test → hosts/conf/store 还原")]
    public async Task DeleteSite_RestoresHostsAndConf()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.Sites.CreateSiteAsync(fx.MakeSite("demo.test"), CancellationToken.None);
        // 先等创建事件落进收集队列再 Clear：否则迟到的 Created 事件会混进删除断言里。
        await WaitForSiteEventAsync(fx, s => s.Name == "demo.test" && s.Created);
        fx.Events.Clear();
        try
        {
            var result = await fx.Sites.DeleteSiteAsync("demo.test", CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            (await File.ReadAllTextAsync(fx.HostsPath)).Should().NotContain("demo.test");
            File.Exists(fx.ConfPath("demo.test")).Should().BeFalse();
            fx.Sites.FindSite("demo.test").Should().BeNull();
            await WaitForSiteEventAsync(fx, s => s.Name == "demo.test" && !s.Created);
            fx.Events.OfType<SiteChanged>().Should().ContainSingle(s => s.Name == "demo.test" && !s.Created);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>删除不存在的站点 → Fail(notFound)。</summary>
    [Fact(DisplayName = "删除不存在 → Fail(notFound)")]
    public async Task DeleteSite_Missing_Fails()
    {
        var fx = await SiteFixture.BuildAsync();
        try
        {
            var result = await fx.Sites.DeleteSiteAsync("nope.test", CancellationToken.None);
            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.site.notFound");
        }
        finally { await fx.DisposeAsync(); }
    }

    // ---- 修改（改端口 / 改域名）----

    /// <summary>改端口 → conf 重新渲染 + 索引更新 + hosts 不重复（A15 修改路径）。</summary>
    [Fact(DisplayName = "改端口 → conf 重渲染 + 索引更新 + hosts 单行")]
    public async Task UpdateSite_ChangePort_RerendersConf()
    {
        var fx = await SiteFixture.BuildAsync();
        try
        {
            await fx.Sites.CreateSiteAsync(fx.MakeSite("demo.test"), CancellationToken.None);

            var result = await fx.Sites.UpdateSiteAsync("demo.test", s => s with { Port = 8088 }, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            var conf = await File.ReadAllTextAsync(fx.ConfPath("demo.test"));
            conf.Should().Contain("listen 8088;");
            (await File.ReadAllTextAsync(fx.AuditPath)).Should().Contain("UpdateSite");
            fx.Sites.FindSite("demo.test")!.Port.Should().Be(8088);
            (await File.ReadAllLinesAsync(fx.HostsPath)).Count(l => l.Contains("demo.test"))
                .Should().Be(2, "改端口不该往 hosts 再写行（每域名仍是 IPv4+IPv6 两行）");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 只改端口 → 其余字段原样保留（PHP 版本/别名/重写）。
    /// 这条是本次实现的头号动机：UI 表单只摆四个字段，若"整份覆盖"就会把 PhpVersion 抹掉，
    /// 站点静默变成静态站（页面白屏，还很难看出是配置被清）。
    /// </summary>
    [Fact(DisplayName = "只改端口 → PHP 版本/别名/重写原样保留")]
    public async Task UpdateSite_KeepsUnspecifiedFields()
    {
        var fx = await SiteFixture.BuildAsync();
        var site = fx.MakeSite("php.test") with
        {
            Type = "php",
            PhpVersion = "8.3",
            Alias = ["alias.test"],
            Rewrite = "location / { try_files $uri /index.php; }",
        };
        try
        {
            await fx.Sites.CreateSiteAsync(site, CancellationToken.None);

            var result = await fx.Sites.UpdateSiteAsync("php.test", s => s with { Port = 8081 }, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            var updated = fx.Sites.FindSite("php.test")!;
            updated.PhpVersion.Should().Be("8.3", "只改端口不该抹掉 PHP 版本");
            updated.Type.Should().Be("php");
            updated.Alias.Should().BeEquivalentTo(["alias.test"]);
            updated.Rewrite.Should().NotBeNullOrWhiteSpace();
            var conf = await File.ReadAllTextAsync(fx.ConfPath("php.test"));
            conf.Should().Contain("fastcgi_pass", "PHP 转发必须还在");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 伪静态站：rewrite include 必须是**绝对路径**（相对路径会被 nginx 按自身 prefix 解析而找不到文件）。
    /// 现场故障（2026-12-04）：rewrite 文件落在 {runpath}/vhost/rewrite-conf/，而 conf 里写的是
    /// <c>include "rewrite-conf/x.conf";</c> —— nginx 以安装根为基准 → <c>nginx -t</c> 直接
    /// 「open() …/rewrite-conf/x.conf failed (2: No such file or directory)」，站点建不成。
    /// </summary>
    [Fact(DisplayName = "伪静态站 → rewrite include 写成绝对路径")]
    public async Task CreateSite_WithRewrite_IncludesAbsolutePath()
    {
        var fx = await SiteFixture.BuildAsync();
        var site = fx.MakeSite("rewrite.test") with
        {
            Type = "php",
            PhpVersion = "8.3",
            Rewrite = "location / { try_files $uri /index.php?$query_string; }",
        };
        try
        {
            var result = await fx.Sites.CreateSiteAsync(site, CancellationToken.None);
            result.Succeeded.Should().BeTrue();

            var conf = await File.ReadAllTextAsync(fx.ConfPath("rewrite.test"));
            var rewriteFile = Path.Combine(fx.VhostRoot, "rewrite-conf", "rewrite.test.conf");
            File.Exists(rewriteFile).Should().BeTrue("rewrite 规则要落盘成独立文件");

            // include 行里必须出现绝对路径（正斜杠形式），且能被解析到真实文件。
            conf.Should().Contain($"include \"{rewriteFile.Replace('\\', '/')}\";",
                "相对 include 会以 nginx 安装根为基准解析 → 找不到文件、nginx -t 红");
            conf.Should().NotContain("include \"rewrite-conf/",
                "相对写法是本次要修掉的缺陷，不得回潮");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>改域名 → 新 conf/hosts 行生成，旧 conf/hosts 行/索引项清掉。</summary>
    [Fact(DisplayName = "改域名 → conf/hosts/索引整体搬迁，旧的不留")]
    public async Task UpdateSite_Rename_MovesEverything()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.Sites.CreateSiteAsync(fx.MakeSite("old.test"), CancellationToken.None);
        fx.Events.Clear();
        try
        {
            var result = await fx.Sites.UpdateSiteAsync("old.test", s => s with { Name = "new.test" }, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            File.Exists(fx.ConfPath("new.test")).Should().BeTrue();
            File.Exists(fx.ConfPath("old.test")).Should().BeFalse("旧域名的 conf 必须删掉，否则两套 server_name 并存");

            var hosts = await File.ReadAllTextAsync(fx.HostsPath);
            hosts.Should().Contain("new.test").And.NotContain("old.test");

            fx.Sites.FindSite("new.test").Should().NotBeNull();
            fx.Sites.FindSite("old.test").Should().BeNull("改名不是新增一个，旧键必须移除");
            fx.Sites.ListSites().Should().HaveCount(1);

            await WaitForSiteEventAsync(fx, s => s.Name == "new.test" && s.Created);
            await WaitForSiteEventAsync(fx, s => s.Name == "old.test" && !s.Created);
            fx.Events.OfType<SiteChanged>().Should().Contain(s => s.Name == "new.test" && s.Created);
            fx.Events.OfType<SiteChanged>().Should().Contain(s => s.Name == "old.test" && !s.Created);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>改名 + 改端口同时进行：不得把自己（旧名）当成端口冲突。</summary>
    [Fact(DisplayName = "改名+改端口 → 不自撞（旧名排除在冲突检查外）")]
    public async Task UpdateSite_RenameWithSamePort_NoSelfConflict()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.Sites.CreateSiteAsync(fx.MakeSite("old.test") with { Port = 8080 }, CancellationToken.None);
        try
        {
            var result = await fx.Sites.UpdateSiteAsync(
                "old.test", s => s with { Name = "new.test", Port = 8080 }, CancellationToken.None);

            result.Succeeded.Should().BeTrue("更新时旧名还在索引里，不排除就会自己撞自己");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>改端口到另一个站点也在用的端口 → 允许（server_name 区分），新端口落盘。</summary>
    [Fact(DisplayName = "改端口与别的站点相同 → 允许")]
    public async Task UpdateSite_SamePortAsOtherSite_Allowed()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.Sites.CreateSiteAsync(fx.MakeSite("a.test") with { Port = 8080 }, CancellationToken.None);
        await fx.Sites.CreateSiteAsync(fx.MakeSite("b.test"), CancellationToken.None);
        try
        {
            var result = await fx.Sites.UpdateSiteAsync("b.test", s => s with { Port = 8080 }, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            fx.Sites.FindSite("b.test")!.Port.Should().Be(8080);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// nginx -t 失败 → 回滚到写入前的 conf（旧文本还在），索引不变。
    /// 与创建的区别：创建时回滚=删掉新文件；修改时回滚=还原旧内容——把旧内容删掉等于毁掉一个能用的站点。
    /// </summary>
    [Fact(DisplayName = "改端口后 -t 失败 → conf 还原为旧内容 + 索引不变")]
    public async Task UpdateSite_ConfTestFails_RestoresPreviousConf()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        await fx.Sites.CreateSiteAsync(fx.MakeSite("demo.test"), CancellationToken.None);
        fx.Executor.RunExitCode = 1; // 模拟 nginx -t 校验失败
        try
        {
            var result = await fx.Sites.UpdateSiteAsync("demo.test", s => s with { Port = 8088 }, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.site.confTestFailed");
            var conf = await File.ReadAllTextAsync(fx.ConfPath("demo.test"));
            conf.Should().Contain("listen 80;", "校验失败要回到旧配置，而不是把站点配置删掉");
            fx.Sites.FindSite("demo.test")!.Port.Should().Be(80);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>改不存在的站点 → Fail(notFound)。</summary>
    [Fact(DisplayName = "修改不存在 → Fail(notFound)")]
    public async Task UpdateSite_Missing_Fails()
    {
        var fx = await SiteFixture.BuildAsync();
        try
        {
            var result = await fx.Sites.UpdateSiteAsync("nope.test", s => s with { Port = 8088 }, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.site.notFound");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>改成非法域名 → Fail(invalidName)，且不落任何文件。</summary>
    [Fact(DisplayName = "改成非法域名 → Fail(invalidName)，不落盘")]
    public async Task UpdateSite_InvalidName_Rejected()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.Sites.CreateSiteAsync(fx.MakeSite("ok.test"), CancellationToken.None);
        try
        {
            var result = await fx.Sites.UpdateSiteAsync(
                "ok.test", s => s with { Name = "../../evil" }, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.site.invalidName");
            File.Exists(Path.Combine(fx.Root, "evil.conf")).Should().BeFalse();
            fx.Sites.FindSite("ok.test").Should().NotBeNull("校验失败不该把原站点丢掉");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 改端口 → 服务器整重启加载新配置。
    /// 为什么断言"重启"而不是"reload"：Windows 版 nginx 的 reload 返回 0 但 worker 起不来
    /// （实测改端口后站点仍在旧端口），所以生效路径必须是 Stop+Start（-t + stop + start 三次命令）。
    /// </summary>
    [Fact(DisplayName = "改端口 → 服务器重启以加载新配置")]
    public async Task UpdateSite_ChangePort_RestartsServer()
    {
        var fx = await SiteFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        await fx.Sites.CreateSiteAsync(fx.MakeSite("demo.test"), CancellationToken.None);
        var runsBefore = fx.Executor.RunCount;
        var spawnsBefore = fx.Executor.SpawnCount;
        try
        {
            var result = await fx.Sites.UpdateSiteAsync("demo.test", s => s with { Port = 8088 }, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            // RunCount 覆盖 -t 与 graceful 停止命令；SpawnCount 覆盖重新拉起（start）。
            fx.Executor.RunCount.Should().BeGreaterThanOrEqualTo(runsBefore + 2, "-t 校验 + 停止命令");
            fx.Executor.SpawnCount.Should().Be(spawnsBefore + 1, "必须重新拉起服务器，新 listen 才会生效");
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().NotBeNull("更新完成后服务应仍在运行");
        }
        finally { await fx.DisposeAsync(); }
    }

    // ---- 安全：站点名（路径穿越 / 注入）----

    /// <summary>路径穿越名 → Fail(invalidName)，且不得在 vhost 目录之外落任何文件。</summary>
    [Theory(DisplayName = "非法站点名 → Fail(invalidName)，不落盘")]
    [InlineData("../../evil")]
    [InlineData("a/b")]
    [InlineData("a.test\n0.0.0.0 evil.test")]
    [InlineData("a.test;root /;")]
    [InlineData("a b")]
    [InlineData("-lead.test")]
    public async Task CreateSite_InvalidName_Rejected(string name)
    {
        var fx = await SiteFixture.BuildAsync();
        try
        {
            var result = await fx.Sites.CreateSiteAsync(fx.MakeSite(name), CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.site.invalidName");

            // 既不能穿越出去，也不能把换行注入 hosts。
            File.Exists(Path.Combine(fx.Root, "evil.conf")).Should().BeFalse();
            (await File.ReadAllTextAsync(fx.HostsPath)).Should().NotContain("evil.test");
            fx.Sites.FindSite(name).Should().BeNull();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>别名非法（含换行）→ Fail(invalidName)：别名同样进 nginx 与 hosts。</summary>
    [Fact(DisplayName = "非法别名 → Fail(invalidName)")]
    public async Task CreateSite_InvalidAlias_Rejected()
    {
        var fx = await SiteFixture.BuildAsync();
        var site = fx.MakeSite("ok.test") with { Alias = ["good.test", "bad.test\n0.0.0.0 evil.test"] };
        try
        {
            var result = await fx.Sites.CreateSiteAsync(site, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.site.invalidName");
            (await File.ReadAllTextAsync(fx.HostsPath)).Should().NotContain("ok.test");
        }
        finally { await fx.DisposeAsync(); }
    }

    // ---- 测试夹具 ----

    /// <summary>
    /// 站点测试夹具：临时目录 + nginx 档案 + 生命周期协调器 + 站点协调器全家桶。
    /// hosts 用临时文件（不动真实系统文件）；审计走真实 AuditStore 文件。
    /// </summary>
    private sealed class SiteFixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly PackageComposition _composition;
        private readonly PlatformProfileIndex _profiles;

        public SiteCoordinator Sites { get; }
        public LifecycleCoordinator Coordinator { get; }
        public StubCommandExecutor Executor { get; }
        public ConcurrentQueue<DomainEvent> Events { get; } = new();

        public string Root => _root;
        public required string HostsPath { get; init; }
        public required string VhostRoot { get; init; }
        public required string AuditPath { get; init; }

        private SiteFixture(string root, PackageComposition composition, SiteCoordinator sites,
            LifecycleCoordinator coordinator, StubCommandExecutor executor, PlatformProfileIndex profiles)
        {
            _root = root;
            _composition = composition;
            _profiles = profiles;
            Sites = sites;
            Coordinator = coordinator;
            Executor = executor;
        }

        /// <summary>装配夹具（与 LifecycleCoordinatorTests 同构 + 站点全家桶）。</summary>
        public static async Task<SiteFixture> BuildAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "flyenv-site-" + System.Guid.NewGuid().ToString("N"));
            var logger = LoggingBootstrapper.Configure();
            var registry = new FlyEnv.Application.Concurrency.BackgroundTaskRegistry();
            var events = new EventBus(logger, registry);
            var paths = new PathConfiguration(root);
            var composition = PackageComposition.Build(paths, events);

            // nginx 档案（与生命周期测试同构；gateway 解析 bin 用）。
            var profilesDir = Path.Combine(root, "Profiles", "Nginx");
            Directory.CreateDirectory(profilesDir);
            await File.WriteAllTextAsync(Path.Combine(profilesDir, "PlatformProfile.json"),
                """{"module":{"app":"nginx","category":"WebServer","displayName":"Nginx"},"versionProbe":{"command":"nginx","arguments":["-v"],"regex":"nginx/(\\d+\\.\\d+\\.\\d+)"},"platforms":{"win":{"package":{"app":"nginx"},"binLayout":["{root}/nginx.exe"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/nginx.exe","stopArguments":["-s","quit"]},"linux":{"package":{"app":"nginx","libcVariants":["glibc","musl"]},"binLayout":["{root}/sbin/nginx"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/sbin/nginx","stopArguments":["-s","quit"]},"macos":{"package":{"app":"nginx"},"binLayout":["{root}/sbin/nginx"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/sbin/nginx","stopArguments":["-s","quit"]}}}""",
                CancellationToken.None);
            var profiles = new PlatformProfileIndex(Path.Combine(root, "Profiles"));
            await profiles.LoadAsync(CancellationToken.None);

            var executor = new StubCommandExecutor();
            var keyedLock = new KeyedLock();
            var envContributions = new EnvironmentContributionRegistry();
            envContributions.Register(ModuleEnvironmentContributions.All);
            var runtimeStore = new RuntimeStore(paths);
            var coordinator = new LifecycleCoordinator(
                keyedLock, events, executor, composition.Store, profiles, envContributions, runtimeStore, composition.Platform, logger,
                livenessWindow: TimeSpan.Zero, // 测试：跳过存活等待（Stub 以 ProcessAlive 可控）
                stopExitWindow: TimeSpan.Zero); // 同上：Stub 的 WaitForExitAsync 是常驻语义，不等真退出

            // 站点全家桶：hosts（临时文件）+ 证书 + 网关 + 协调器。
            var hostsPath = Path.Combine(root, "hosts");
            await File.WriteAllTextAsync(hostsPath, "# 测试 hosts\n127.0.0.1 localhost\n");
            var vhostRoot = Path.Combine(root, "vhost");
            var auditPath = Path.Combine(root, "audit.jsonl");
            var gateway = new WebServerGateway(keyedLock, executor, coordinator, profiles, composition.Platform, logger);
            var sites = new SiteCoordinator(
                keyedLock, events, new SiteStore(Path.Combine(root, "sites.json")),
                new HostsFileService(hostsPath), new CertificateService(), gateway,
                new AuditStore(auditPath), vhostRoot, logger);

            var fx = new SiteFixture(root, composition, sites, coordinator, executor, profiles)
            {
                HostsPath = hostsPath,
                VhostRoot = vhostRoot,
                AuditPath = auditPath,
            };
            events.Subscribe<SiteChanged>((e, _) => { fx.Events.Enqueue(e); return Task.CompletedTask; });
            return fx;
        }

        /// <summary>构造标准站点（root=临时目录已存在；port 避开常用）。</summary>
        public SiteSpec MakeSite(string name) => new()
        {
            Name = name, Root = Root, Port = 80, Type = "static",
        };

        /// <summary>站点 vhost conf 路径。</summary>
        public string ConfPath(string name) => Path.Combine(VhostRoot, "nginx", name + ".conf");

        /// <summary>在索引中登记 Installed 包（同 LifecycleCoordinatorTests）。</summary>
        public Task RegisterInstalledAsync(string app, string version)
        {
            var extractDir = Path.Combine(_root, "modules", app, version);
            Directory.CreateDirectory(extractDir);

            // 造出 binLayout 指向的可执行文件：启动前会校验它真实存在（见 LifecycleCoordinator 3-pre）。
            // 只建空目录的夹具在真实的 Installed 条目里不存在——安装必然解压出了二进制。
            var profile = _profiles.TryResolve(new ModuleFlag(app));
            var section = profile is null
                ? null
                : new PlatformProfileResolver().Resolve(profile, _composition.Platform, out _);
            var binPath = section is null ? null : ServiceBinPath.Render(extractDir, section.BinLayout);
            if (binPath is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(binPath)!);
                File.WriteAllText(binPath, string.Empty);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(binPath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var id = PackageManager.BuildIdentity(new ModuleFlag(app), version, _composition.Platform);
            return _composition.Store.RegisterAsync(new PackageIndexEntry
            {
                Identity = id, State = PackageState.Installed,
                ExtractDir = extractDir, ZipPath = string.Empty, Url = string.Empty,
            }, CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            _composition.Dispose();
            try { Directory.Delete(_root, recursive: true); }
            catch (Exception) { /* 忽略清理异常 */ }
        }
    }
}
