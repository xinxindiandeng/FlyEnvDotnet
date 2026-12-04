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
        using var releaser = await _gate.AcquireAsync("site:" + originalName, ct).ConfigureAwait(false);

        var current = _store.Find(originalName);
        if (current is null)
            return Fail("app.site.notFound", ApplicationStrings.SiteNotFound, originalName);

        var updated = mutate(current);

        // ① 校验（与创建同一条 PathGuard：域名双约束 + 根目录存在；同端口允许）。
        if (!SiteNameValidator.IsValid(updated.Name) || updated.Alias.Any(a => !SiteNameValidator.IsValid(a)))
            return Fail("app.site.invalidName", ApplicationStrings.SiteInvalidName, updated.Name);
        if (!Directory.Exists(updated.Root))
            return Fail("app.site.rootMissing", ApplicationStrings.SiteRootMissing, updated.Root);

        var renamed = !string.Equals(originalName, updated.Name, StringComparison.OrdinalIgnoreCase);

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

        // conf：vhost + rewrite 文件移除（不存在则跳过）。
        DeleteIfExists(VhostConfPath(name));
        DeleteIfExists(RewriteConfPath(name));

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

    // ---- 内部实现 ----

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
        // rewrite 路径传**绝对**路径：nginx 的相对 include 以自身 prefix（安装根）为基准，
        // 而 rewrite 文件在运行目录的 vhost/rewrite-conf 下 —— 相对写法会让 nginx -t 直接报文件不存在。
        File.WriteAllText(confPath, NginxConfRenderer.Render(site, rewritePath));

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

    // vhost 目录布局：{vhostRoot}/nginx/{name}.conf、rewrite-conf/{name}.conf、ssl/{name}.pem|.key。
    // 三个 helper 是路径构造的唯一入口，统一在此断言站点名合法（纵深防御：
    // 上层已校验，但任何新调用点都不该有第二次机会把 "../" 拼进路径）。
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
