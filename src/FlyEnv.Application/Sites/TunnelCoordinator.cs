using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Execution;
using Serilog;

namespace FlyEnv.Application.Sites;

/// <summary>
/// Cloudflare Tunnel 托管协调器（A15 / P4 结转）。
/// 站点隧道配置（域名→本地 URL）→ 拉起 cloudflared 托管进程 → 状态查询。
/// 决策：按 tunnel:{site} 单飞（同 A3 仲裁模式）；cloudflared 为外部二进制、
/// 非包管理模块，不占用 service:{flag} 命名空间，不要求 Installed 前置。
/// ponytail: 隧道 PID 内存态（进程重启后丢失去向）；接入 A11 RuntimeStore 持久化随 A12 处置链升级。
/// </summary>
public sealed class TunnelCoordinator
{
    /// <summary>隧道运行态（内存登记）。</summary>
    public sealed record TunnelStatus(int Pid, DateTimeOffset StartedAt);

    private readonly ConcurrentDictionary<string, TunnelStatus> _tunnels =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly IKeyedLock _gate;
    private readonly ICommandExecutor _executor;
    private readonly ISiteStore _sites;
    private readonly ILogger _logger;

    /// <summary>构造隧道协调器（依赖构造注入）。</summary>
    public TunnelCoordinator(IKeyedLock gate, ICommandExecutor executor, ISiteStore sites, ILogger logger)
    {
        _gate = gate;
        _executor = executor;
        _sites = sites;
        _logger = logger;
    }

    /// <summary>
    /// 启动站点隧道（cloudflared tunnel --url {local} --hostname {domain}）。
    /// 前置：站点存在且 Tunnel.Enabled=true；单飞，已在跑拒绝。
    /// </summary>
    public async Task<OperationResult> StartAsync(string siteName, CancellationToken ct)
    {
        using var releaser = await _gate.AcquireAsync("tunnel:" + siteName, ct).ConfigureAwait(false);

        var site = _sites.Find(siteName);
        if (site is null)
            return Fail("app.tunnel.siteNotFound", ApplicationStrings.SiteNotFound, siteName);
        if (!site.Tunnel.Enabled)
            return Fail("app.tunnel.disabled", ApplicationStrings.TunnelDisabled, siteName);
        if (_tunnels.ContainsKey(siteName))
            return Fail("app.tunnel.alreadyRunning", ApplicationStrings.TunnelAlreadyRunning, siteName);

        try
        {
            var pid = await _executor.SpawnTreeAsync(new CommandRequest
            {
                FileName = "cloudflared",
                Arguments = new[] { "tunnel", "--url", site.Tunnel.LocalUrl, "--hostname", site.Name },
                WorkingDirectory = System.Environment.CurrentDirectory,
            }, ct).ConfigureAwait(false);

            _tunnels[siteName] = new TunnelStatus(pid, DateTimeOffset.UtcNow);
            _logger.Information("隧道已启动 {Site} → {Url} pid={Pid}", siteName, site.Tunnel.LocalUrl, pid);
            return OperationResult.Ok();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "隧道启动失败 {Site}", siteName);
            return Fail("app.tunnel.startFailed", ApplicationStrings.TunnelStartFailed, siteName, ex.Message);
        }
    }

    /// <summary>
    /// 停止站点隧道（按登记 PID 树杀 cloudflared 进程树）。
    /// </summary>
    public async Task<OperationResult> StopAsync(string siteName, CancellationToken ct)
    {
        using var releaser = await _gate.AcquireAsync("tunnel:" + siteName, ct).ConfigureAwait(false);

        if (!_tunnels.TryRemove(siteName, out var tunnel))
            return Fail("app.tunnel.notRunning", ApplicationStrings.TunnelNotRunning, siteName);

        try
        {
            await _executor.KillTreeAsync(tunnel.Pid, ct).ConfigureAwait(false);
            _logger.Information("隧道已停止 {Site} pid={Pid}", siteName, tunnel.Pid);
            return OperationResult.Ok();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "隧道停止失败 {Site} pid={Pid}", siteName, tunnel.Pid);
            return Fail("app.tunnel.stopFailed", ApplicationStrings.TunnelStopFailed, siteName, ex.Message);
        }
    }

    /// <summary>查询隧道运行态（null=未运行；状态并入站点详情）。</summary>
    public TunnelStatus? Status(string siteName)
        => _tunnels.TryGetValue(siteName, out var t) ? t : null;

    // 构造失败结果（错误码 + i18n 消息 + 详情）。
    private static OperationResult Fail(string code, string format, params object[] args)
        => OperationResult.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode(code),
            Message = string.Format(CultureInfo.CurrentCulture, format, args),
        });
}
