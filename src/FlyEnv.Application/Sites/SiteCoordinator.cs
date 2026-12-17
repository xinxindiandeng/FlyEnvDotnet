using System.Globalization;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Sites;
using Serilog;

namespace FlyEnv.Application.Sites;

/// <summary>
/// 站点协调器（开发文档 A15 / P3 验收清单 5）。
/// 创建：①校验（root/域名/端口冲突）→ ②hosts 幂等写入+备份 → ③自动签发 SSL →
/// ④渲染 nginx conf → ⑤nginx -t 校验 + reload（经 A3 单飞键）→ ⑥持久化+广播+审计。
/// 修改：在旧定义上改字段 → hosts 新行 → conf → nginx -t → 删旧域名残留 → reload → 持久化。
/// 删除：hosts 还原 → conf 移除 → reload → 快照移除。单飞：site:{name}。
/// </summary>
public sealed class SiteCoordinator : ISiteAdmin
{
    private readonly IKeyedLock _gate;
    private readonly IEventBus _events;
    private readonly ISiteStore _store;
    private readonly HostsFileService _hosts;
    private readonly CertificateService _certs;
    private readonly WebServerGateway _gateway;
    private readonly IAuditSink _audit;
    private readonly string _vhostRoot;
    private readonly ILogger _logger;
    private long _eventVersion;

    /// <summary>构造站点协调器（vhostRoot=vhost 根目录：nginx/rewrite-conf/ssl 子目录按需创建）。</summary>
    public SiteCoordinator(
        IKeyedLock gate, IEventBus events, ISiteStore store, HostsFileService hosts,
        CertificateService certs, WebServerGateway gateway, IAuditSink audit,
        string vhostRoot, ILogger logger)
    {
        _gate = gate;
        _events = events;
        _store = store;
        _hosts = hosts;
        _certs = certs;
        _gateway = gateway;
        _audit = audit;
        _vhostRoot = vhostRoot;
        _logger = logger;
    }

    /// <summary>
    /// 创建/更新站点（A15 六步；非幂等不回滚，失败上报真实状态）。
    /// </summary>
    /// <param name="site">站点定义。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="skipHosts">
    /// 跳过 hosts 写入（默认 false）。用于无管理员权限的环境（CI/沙箱）、
    /// 或用户自己维护域名解析的场合：此时站点 conf 照常渲染，访问需自行把域名指向 127.0.0.1。
    /// </param>
    public async Task<OperationResult> CreateSiteAsync(SiteSpec site, CancellationToken ct, bool skipHosts = false)
    {
        // 域名归一必须在取锁之前：`demo.test:8080` 与 `demo.test` 归一后是同一个站点，
        // 锁键若用原文，两条并发请求会各拿一把锁、同时写同一个 conf。
        if (Normalize(ref site) is { } normalizeFailure)
            return normalizeFailure;

        using var releaser = await _gate.AcquireAsync("site:" + site.Name, ct).ConfigureAwait(false);

        // ① PathGuard：域名合法 + 根目录存在。
        // 站点名会进入文件路径/nginx 指令/hosts 行三处，必须按"主机名 + 文件名"双约束校验
        // （仅挡空格不够：../ 可路径穿越，换行可注入 nginx 指令与 hosts 行）。
        // 同端口不拦：nginx 按 server_name（SNI）区分站点，多个站点共用 80/443 是常规用法；
        // 真正的监听冲突交给 nginx -t 报（步骤⑤会回滚）。
        if (!SiteNameValidator.IsValid(site.Name) || site.Alias.Any(a => !SiteNameValidator.IsValid(a)))
            return Fail("app.site.invalidName", ApplicationStrings.SiteInvalidName, site.Name);
        if (!Directory.Exists(site.Root))
            return Fail("app.site.rootMissing", ApplicationStrings.SiteRootMissing, site.Root);

        // 同名一律拒绝（改字段走 UpdateSiteAsync）。
        // 为什么必须挡：存储按域名做主键且 SaveAsync 是 upsert，不挡就会把旧站的记录、
        // conf、证书一并覆盖成本次表单的值——用户以为"新建了一个"，实际"改掉了另一个"，
        // 且旧站点从列表里消失、根目录指向被换掉，事后无从解释（实测：同名再建一次，
        // sites.json 仍是 1 条，内容全变）。
        // 上游只拒绝「同名 + 同端口」，因为它的 conf 按 id 命名、允许同名不同端口；
        // 本工程 conf 按域名命名，同名不同端口无从落地，故取更严格的判据。
        if (_store.Find(site.Name) is not null)
            return Fail("app.site.exists", ApplicationStrings.SiteExists, site.Name);

        // 框架识别：根目录像 WordPress / Laravel / ThinkPHP / Yii 且用户没给 rewrite 时自动补伪静态
        // （Laravel/ThinkPHP 还会按 public/index.php 这个证据把根收到 public/）。
        // 放在 hosts/conf 之前，后续模型、落盘、持久化看到的都是同一份「最终定义」。
        var hadRewrite = !string.IsNullOrWhiteSpace(site.Rewrite);
        site = FrameworkRewrite.Apply(site);
        if (!hadRewrite && !string.IsNullOrWhiteSpace(site.Rewrite))
            _logger.Information("已按根目录特征自动填入伪静态规则（生效根目录 → {Root}）", site.Root);

        // phpMyAdmin 站点（根目录是官方包布局）：先补 config.inc.php。
        // 官方包只有 config.sample.inc.php，缺 config.inc.php 时 phpMyAdmin 5.x 直接报配置缺失。
        // 放在协调器而不是 UI：CLI 与桌面走同一条建站路径（2026-12-04）。
        PhpMyAdminConfigBootstrapper.EnsureConfigFile(site.Root);

        // ② hosts：127.0.0.1 {domain} {alias...}（幂等；首改前自动备份）。
        // 写 hosts 需要管理员权限，失败要变成可读错误而不是未捕获异常（2026-12-03 实测）。
        if (!skipHosts && await AddHostsAsync(site, ct).ConfigureAwait(false) is { } hostsFailure)
            return hostsFailure;

        // ③ SSL：autoSsl 且未签发 → 自签证书落盘，路径回填 Site.ssl。
        if (site.Ssl.UseSsl && site.Ssl.AutoSsl && string.IsNullOrEmpty(site.Ssl.Cert))
        {
            var (cert, key) = SslPaths(site.Name);
            await _certs.IssueAsync(site.Name, site.Alias, cert, key, ct).ConfigureAwait(false);
            site = site with { Ssl = site.Ssl with { Cert = cert, Key = key } };
        }

        // ④ 渲染 vhost conf + rewrite 文件落盘（保留回滚动作：同名重建失败时得把旧 conf 还回去）。
        var rollback = RenderConf(site);

        // ⑤ nginx -t 校验（失败回滚 conf）+ 让配置生效（重启）；服务器未运行 → 两者均降级跳过（下次启动加载 conf）。
        var test = await BestEffortAsync(ct => _gateway.ValidateConfigAsync("nginx", ct), ct).ConfigureAwait(false);
        if (!test.Succeeded)
        {
            rollback(); // conf 非法 → 回到写入前（新站点=删除；覆盖已有站点=还原旧文本）
            return test;
        }
        var apply = await BestEffortAsync(
            ct => _gateway.ApplyConfigAsync("nginx", ct), ct).ConfigureAwait(false);
        if (!apply.Succeeded)
            return apply; // conf 已落盘；生效失败保留数据，上报真实状态（用户可手动重启服务器）

        // ⑥ 持久化 + 广播 + 审计。
        await _store.SaveAsync(site, ct).ConfigureAwait(false);
        await PublishSiteChangedAsync(site.Name, created: true).ConfigureAwait(false);
        await AuditAsync("CreateSite", site.Name, ct).ConfigureAwait(false);
        _logger.Information("站点已创建 {Site} → {Root}", site.Name, site.Root);
        return OperationResult.Ok();
    }

    /// <summary>
    /// 修改站点：在现有定义上改字段（端口/域名/根目录/类型/PHP 版本…），**未改的字段原样保留**。
    /// <para>
    /// 为什么参数是「回调拿旧定义」而不是「传一整份新 SiteSpec」：SiteSpec 有十几个字段，
    /// 传整份会让「只想改端口」变成「把 PHP 版本/SSL/反代/重写一起清空」——调用方没填的字段
    /// 会静默变成默认值（实测场景：改 phpMyAdmin 站点的端口把 PhpVersion 抹掉，站点变静态站、白屏）。
    /// 回调强制先看旧值，改什么写什么。
    /// </para>
    /// <para>
    /// 改名（域名变更）= 换 conf 文件名 + 换 hosts 行 + 换证书。顺序有讲究：旧 conf 与旧证书
    /// 必须留到新 conf 通过 <c>nginx -t</c> 之后再删——先删旧证书会让 <c>nginx -t</c> 撞上
    /// 「旧 conf 引用了已不存在的证书」而整体报错，一个本来正确的新配置被旧残留拖红。
    /// </para>
    /// </summary>
    /// <param name="originalName">当前站点名（域名）。</param>
    /// <param name="mutate">收到旧定义，返回新定义。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="skipHosts">跳过 hosts 写入。</param>
    public async Task<OperationResult> UpdateSiteAsync(
        string originalName, Func<SiteSpec, SiteSpec> mutate, CancellationToken ct, bool skipHosts = false)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        // 原站点名同样允许粘成 URL 形状（`http://demo.test/`）：查找只认归一后的主机名，
        // 端口部分是本次编辑的内容，不是定位条件。
        if (SiteAddressParser.TryParse(originalName, out var origin, out _))
            originalName = origin.Name;

        using var releaser = await _gate.AcquireAsync("site:" + originalName, ct).ConfigureAwait(false);

        var current = _store.Find(originalName);
        if (current is null)
            return Fail("app.site.notFound", ApplicationStrings.SiteNotFound, originalName);

        var updated = mutate(current);

        // 域名归一（改域名时同样受用）：`--name new.test:8081` 里的端口要落到 Port 上，
        // 否则 ':' 会被校验判成非法域名，而用户改的其实是端口。
        if (Normalize(ref updated) is { } normalizeFailure)
            return normalizeFailure;

        // ① 校验（与创建同一条 PathGuard：域名双约束 + 根目录存在；同端口允许）。
        if (!SiteNameValidator.IsValid(updated.Name) || updated.Alias.Any(a => !SiteNameValidator.IsValid(a)))
            return Fail("app.site.invalidName", ApplicationStrings.SiteInvalidName, updated.Name);
        if (!Directory.Exists(updated.Root))
            return Fail("app.site.rootMissing", ApplicationStrings.SiteRootMissing, updated.Root);

        var renamed = !string.Equals(originalName, updated.Name, StringComparison.OrdinalIgnoreCase);

        // 改名不能改成已存在的站点：存储按域名做主键且 SaveAsync 是 upsert，
        // 允许的话会连 conf/证书/记录一起覆盖掉别人——用户看到的是"两个站点合成一个"，
        // 旧站点的根目录被换掉、从列表消失，且没有任何提示（与创建时的同名拒绝同一判据）。
        // renamed 已排除仅大小写差异，因此这里 Find 命中就一定是另一个站点。
        if (renamed && _store.Find(updated.Name) is not null)
            return Fail("app.site.exists", ApplicationStrings.SiteExists, updated.Name);

        // ② hosts：先写新域名行（幂等）。旧行留到 conf 校验通过后再删。
        if (!skipHosts && await AddHostsAsync(updated, ct).ConfigureAwait(false) is { } hostsFailure)
            return hostsFailure;

        // ③ SSL：证书与域名绑定，改名后必须重新签发（否则新 conf 里写的是旧域名的证书）；
        // 编辑时刚开启 SSL（原站点没有证书）也要现在签发，否则 conf 引用空证书路径、nginx -t 直接失败。
        var (oldCert, oldKey) = ("", "");
        if (updated.Ssl.UseSsl && updated.Ssl.AutoSsl
            && (renamed || string.IsNullOrEmpty(updated.Ssl.Cert)))
        {
            var (cert, key) = SslPaths(updated.Name);
            await _certs.IssueAsync(updated.Name, updated.Alias, cert, key, ct).ConfigureAwait(false);
            updated = updated with { Ssl = updated.Ssl with { Cert = cert, Key = key } };
            (oldCert, oldKey) = SslPaths(originalName);
        }

        // ④ 渲染 conf（同名=覆盖，改名=新增；两种都留好回滚）。
        var rollback = RenderConf(updated);

        // ⑤ nginx -t（失败回滚本次写入；此时旧 conf/旧证书都还在，不会因改名而校验失败）。
        var test = await BestEffortAsync(ct => _gateway.ValidateConfigAsync("nginx", ct), ct).ConfigureAwait(false);
        if (!test.Succeeded)
        {
            rollback();
            return test;
        }

        // ⑥ 校验通过 → 清旧域名残留（conf/rewrite/证书/hosts 行）。
        if (renamed)
        {
            DeleteIfExists(VhostConfPath(originalName));
            DeleteIfExists(RewriteConfPath(originalName));
            // 日志跟着改名走：留下的旧日志既无人认领，又会在同名重建时冒充新站点的记录。
            DeleteIfExists(AccessLogPath(originalName));
            DeleteIfExists(ErrorLogPath(originalName));
            if (oldCert.Length > 0)
            {
                DeleteIfExists(oldCert);
                DeleteIfExists(oldKey);
            }
            if (!skipHosts)
                await _hosts.RemoveSiteAsync(originalName, ct).ConfigureAwait(false);
        }

        // ⑦ 让配置生效（重启服务器）→ 持久化（改名要先移除旧键，否则索引里会留下两份）→ 广播 → 审计。
        var apply = await BestEffortAsync(
            ct => _gateway.ApplyConfigAsync("nginx", ct), ct).ConfigureAwait(false);
        if (!apply.Succeeded)
            return apply;

        if (renamed)
            await _store.RemoveAsync(originalName, ct).ConfigureAwait(false);
        await _store.SaveAsync(updated, ct).ConfigureAwait(false);
        if (renamed)
            await PublishSiteChangedAsync(originalName, created: false).ConfigureAwait(false);
        await PublishSiteChangedAsync(updated.Name, created: true).ConfigureAwait(false);
        await AuditAsync("UpdateSite", updated.Name, ct).ConfigureAwait(false);

        _logger.Information("站点已更新 {Old} → {New}（端口 {Port}）", originalName, updated.Name, updated.Port);
        return OperationResult.Ok();
    }

    /// <summary>
    /// 删除站点：hosts 还原 → conf 移除 → 持久化移除 + 广播 + 审计 → reload。
    /// </summary>
    public async Task<OperationResult> DeleteSiteAsync(string name, CancellationToken ct)
    {
        using var releaser = await _gate.AcquireAsync("site:" + name, ct).ConfigureAwait(false);

        var site = _store.Find(name);
        if (site is null)
            return Fail("app.site.notFound", ApplicationStrings.SiteNotFound, name);

        // 历史数据可能含旧版本允许、当前校验拒绝的名字（如含空格）。这种名字绝不能拼路径，
        // 但必须能删掉记录——否则用户的坏站点永远清不掉。
        if (!SiteNameValidator.IsValid(name))
        {
            _logger.Warning("站点名不合法，跳过 conf 清理，仅移除记录 {Site}", name);
            await _hosts.RemoveSiteAsync(name, ct).ConfigureAwait(false);
            await _store.RemoveAsync(name, ct).ConfigureAwait(false);
            await PublishSiteChangedAsync(name, created: false).ConfigureAwait(false);
            await AuditAsync("DeleteSite", name, ct).ConfigureAwait(false);
            return OperationResult.Ok();
        }

        // hosts：移除域名行（幂等）。
        await _hosts.RemoveSiteAsync(name, ct).ConfigureAwait(false);

        // conf：vhost + rewrite + 站点日志文件移除（不存在则跳过）。
        DeleteIfExists(VhostConfPath(name));
        DeleteIfExists(RewriteConfPath(name));
        DeleteIfExists(AccessLogPath(name));
        DeleteIfExists(ErrorLogPath(name));

        // 快照移除 + 广播 + 审计。
        await _store.RemoveAsync(name, ct).ConfigureAwait(false);
        await PublishSiteChangedAsync(name, created: false).ConfigureAwait(false);
        await AuditAsync("DeleteSite", name, ct).ConfigureAwait(false);

        // reload（best-effort：服务器未运行跳过；其它失败仅告警——站点数据已移除）。
        // 同样走 ApplyConfigAsync 而不是 reload：删掉的 conf 若没被真正卸载，站点会继续对外服务，
        // "删了却还在跑"比多一次重启难解释得多。
        var reload = await BestEffortAsync(ct => _gateway.ApplyConfigAsync("nginx", ct), ct).ConfigureAwait(false);
        if (!reload.Succeeded)
            _logger.Warning("站点 {Site} 已删除但服务器未能加载新配置（可稍后手动重启）", name);

        _logger.Information("站点已删除 {Site}", name);
        return OperationResult.Ok();
    }

    /// <summary>列出全部站点（X4 服务管理页数据源）。</summary>
    public IReadOnlyList<SiteSpec> ListSites() => _store.List();

    /// <summary>查询单个站点。</summary>
    public SiteSpec? FindSite(string name) => _store.Find(name);

    /// <summary>读取站点生成的 vhost conf（站不存在/文件缺失返回 null）。</summary>
    public string? GetVhostConfig(string name)
    {
        if (!SiteNameValidator.IsValid(name))
            return null;
        var path = VhostConfPath(name);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>
    /// 保存手动编辑的 vhost conf：写文件 → nginx -t（失败回滚）→ 让配置生效。
    /// <para>
    /// ponytail: 原始 conf 不是唯一事实源——下次在站点表单里保存会用 RenderConf 覆盖手动改动；
    /// 这里只做"高级微调"逃生口，不试图把 conf 反向解析回 SiteSpec。
    /// </para>
    /// </summary>
    public async Task<OperationResult> SaveVhostConfigAsync(string name, string content, CancellationToken ct)
    {
        using var releaser = await _gate.AcquireAsync("site:" + name, ct).ConfigureAwait(false);

        if (_store.Find(name) is null)
            return Fail("app.site.notFound", ApplicationStrings.SiteNotFound, name);
        if (!SiteNameValidator.IsValid(name))
            return Fail("app.site.invalidName", ApplicationStrings.SiteInvalidName, name);

        var path = VhostConfPath(name);
        var before = Snapshot(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);

        var test = await BestEffortAsync(ct => _gateway.ValidateConfigAsync("nginx", ct), ct).ConfigureAwait(false);
        if (!test.Succeeded)
        {
            Restore(path, before);
            return test;
        }

        var apply = await BestEffortAsync(
            ct => _gateway.ApplyConfigAsync("nginx", ct), ct).ConfigureAwait(false);
        if (!apply.Succeeded)
            return apply;

        await AuditAsync("SaveSiteConfig", name, ct).ConfigureAwait(false);
        _logger.Information("站点配置已手动保存 {Site}", name);
        return OperationResult.Ok();
    }

    // ---- 内部实现 ----

    // 域名归一：接受 `http://demo.test:8080/` 这类粘贴输入，拆成「小写主机名 + 端口」。
    // 返回 null=已归一；非 null=调用方应原样返回的失败结果。
    private static OperationResult? Normalize(ref SiteSpec site)
    {
        if (!SiteAddressParser.TryParse(site.Name, out var address, out var error))
        {
            return error == SiteAddressError.BadPort
                ? Fail("app.site.invalidPort", ApplicationStrings.SiteInvalidPort, site.Name)
                : Fail("app.site.invalidName", ApplicationStrings.SiteInvalidName, site.Name);
        }

        // 域名里写明的端口优先于端口字段：`demo.test:8080` + 端口框留 80（粘贴场景）时，
        // 让字段赢会把站点悄悄跑到 80 —— 用户看到的端口和输入的不一致，且没有任何提示。
        site = site with { Name = address.Name, Port = address.Port ?? site.Port };
        return null;
    }

    // best-effort 包装：服务器未运行（notRunning）→ 视为跳过（Ok，conf 落盘即成功）；其它失败原样上报。
    private async Task<OperationResult> BestEffortAsync(
        Func<CancellationToken, Task<OperationResult>> op, CancellationToken ct)
    {
        var result = await op(ct).ConfigureAwait(false);
        if (!result.Succeeded && result.Error!.Code.Code == "app.service.notRunning")
        {
            _logger.Information("服务器未运行，跳过（conf 已落盘，下次启动加载）");
            return OperationResult.Ok();
        }
        return result;
    }

    // hosts 写入（幂等）。返回 null=成功；非 null=调用方应原样返回的失败结果。
    // 权限不足是可预期失败：给可读文案 + 一条告警日志，不把异常对象（及其堆栈）抛给用户。
    private async Task<OperationResult?> AddHostsAsync(SiteSpec site, CancellationToken ct)
    {
        try
        {
            await _hosts.AddSiteAsync(site.Name, site.Alias, ct).ConfigureAwait(false);
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            _logger.Warning("写入 hosts 被拒绝（需要管理员权限）：{Path}", _hosts.HostsPath);
            return Fail("app.site.hostsDenied", ApplicationStrings.SiteHostsDenied, _hosts.HostsPath);
        }
        catch (IOException ex)
        {
            _logger.Warning("写入 hosts 失败：{Path}（{Reason}）", _hosts.HostsPath, ex.Message);
            return Fail("app.site.hostsDenied", ApplicationStrings.SiteHostsDenied, _hosts.HostsPath);
        }
    }

    // 渲染 + 落盘 vhost conf 与 rewrite conf，返回「回到写入前」的动作。
    // 为什么要回滚动作：nginx -t 失败时不能把站点留在半截状态——新建的要删掉，
    // 覆盖已有站点的要把旧文本还回去（早期实现一律 File.Delete，重建同名站点校验失败
    // 会把原有能用的 conf 一起抹掉）。
    private Action RenderConf(SiteSpec site)
    {
        var confPath = VhostConfPath(site.Name);
        var rewritePath = RewriteConfPath(site.Name);
        var confBefore = Snapshot(confPath);
        var rewriteBefore = Snapshot(rewritePath);

        Directory.CreateDirectory(Path.GetDirectoryName(confPath)!);
        // 日志目录必须先建好：conf 里写了 access_log 之后，nginx 发现目录不存在会**拒绝启动**。
        Directory.CreateDirectory(LogDirPath());
        // rewrite 路径传**绝对**路径：nginx 的相对 include 以自身 prefix（安装根）为基准，
        // 而 rewrite 文件在运行目录的 vhost/rewrite-conf 下 —— 相对写法会让 nginx -t 直接报文件不存在。
        File.WriteAllText(confPath, NginxConfRenderer.Render(site, rewritePath, LogDirPath()));

        if (!string.IsNullOrWhiteSpace(site.Rewrite))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(rewritePath)!);
            File.WriteAllText(rewritePath, NginxConfRenderer.RenderRewrite(site));
        }
        else
        {
            DeleteIfExists(rewritePath);
        }

        return () =>
        {
            Restore(confPath, confBefore);
            Restore(rewritePath, rewriteBefore);
        };
    }

    private static string? Snapshot(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static void Restore(string path, string? before)
    {
        if (before is null)
        {
            DeleteIfExists(path);
            return;
        }
        File.WriteAllText(path, before);
    }

    // vhost 目录布局：{vhostRoot}/nginx/{name}.conf、rewrite-conf/{name}.conf、ssl/{name}.pem|.key、
    // logs/{name}.log + {name}.error.log。
    // 三个 helper 是路径构造的唯一入口，统一在此断言站点名合法（纵深防御：
    // 上层已校验，但任何新调用点都不该有第二次机会把 "../" 拼进路径）。
    private string LogDirPath() => Path.Combine(_vhostRoot, "logs");

    // 站点日志路径（删除/改名时要一并清掉，否则同名重建会把上一轮的错误混进新站点的日志）。
    private string AccessLogPath(string name)
    {
        SiteNameValidator.Ensure(name);
        return Path.Combine(_vhostRoot, "logs", name + ".log");
    }

    private string ErrorLogPath(string name)
    {
        SiteNameValidator.Ensure(name);
        return Path.Combine(_vhostRoot, "logs", name + ".error.log");
    }

    private string VhostConfPath(string name)
    {
        SiteNameValidator.Ensure(name);
        return Path.Combine(_vhostRoot, "nginx", name + ".conf");
    }

    private string RewriteConfPath(string name)
    {
        SiteNameValidator.Ensure(name);
        return Path.Combine(_vhostRoot, "rewrite-conf", name + ".conf");
    }

    private (string cert, string key) SslPaths(string name)
    {
        SiteNameValidator.Ensure(name);
        return (Path.Combine(_vhostRoot, "ssl", name + ".pem"), Path.Combine(_vhostRoot, "ssl", name + ".key"));
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    // 广播站点变更（Version 单调递增供消费方去重，C7）。
    private async Task PublishSiteChangedAsync(string name, bool created)
    {
        var version = (ulong)Interlocked.Increment(ref _eventVersion);
        await _events.PublishAsync(new SiteChanged
        {
            Name = name, Created = created, Version = version,
        }, CancellationToken.None).ConfigureAwait(false);
    }

    // 审计（A9：配置热更类别，含站点名）。
    private Task AuditAsync(string action, string site, CancellationToken ct)
        => _audit.RecordAsync(new AuditEvent
        {
            Category = AuditCategory.ConfigHotReload,
            Action = action,
            Detail = "site=" + site,
        }, ct);

    private static OperationResult Fail(string code, string format, params object[] args)
        => OperationResult.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode(code),
            Message = string.Format(CultureInfo.CurrentCulture, format, args),
        });
}
