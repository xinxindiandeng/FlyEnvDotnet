using System.Globalization;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using Serilog;

namespace FlyEnv.Application.Sites;

/// <summary>
/// Web 服务器网关（开发文档 A15 步骤④⑤）：conf 校验（nginx -t）与热重载（nginx -s reload）。
/// 与 LifecycleCoordinator 共用 service:{flag} 单飞键（A3 仲裁），避免 reload 与启停并发冲突。
/// ponytail: reload 参数按模块名映射（nginx）；Apache/Caddy 接入时升级为档案字段 ReloadCommand。
/// </summary>
public sealed class WebServerGateway
{
    private readonly IKeyedLock _gate;
    private readonly ICommandExecutor _executor;
    private readonly ILifecycleCoordinator _lifecycle;
    private readonly PlatformProfileIndex _profiles;
    private readonly IPlatformInfo _platform;
    private readonly PlatformProfileResolver _resolver = new();
    private readonly ILogger _logger;

    /// <summary>构造网关（全部依赖构造注入）。</summary>
    public WebServerGateway(
        IKeyedLock gate, ICommandExecutor executor, ILifecycleCoordinator lifecycle,
        PlatformProfileIndex profiles, IPlatformInfo platform, ILogger logger)
    {
        _gate = gate;
        _executor = executor;
        _lifecycle = lifecycle;
        _profiles = profiles;
        _platform = platform;
        _logger = logger;
    }

    /// <summary>
    /// 校验 Web 服务器配置（nginx -t）：站点 conf 写盘后、reload 前调用。
    /// </summary>
    /// <param name="server">服务器模块名（如 nginx）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>成功=配置合法；失败=服务器未运行/校验退出码非 0。</returns>
    public Task<OperationResult> ValidateConfigAsync(string server, CancellationToken ct)
        => RunServerCommandAsync(server, ["-t"], "app.site.confTestFailed", ApplicationStrings.SiteConfTestFailed, ct);

    /// <summary>
    /// 让新配置**真正生效**：服务器在运行就整重启（Stop + Start），没在运行则跳过（conf 落盘，下次启动加载）。
    /// <para>
    /// 为什么不用 <c>nginx -s reload</c>（2026-12-03 实测结论）：
    /// Windows 版 nginx 的 reload 只是给 master 发信号，新 worker 起不来时 master 只在 error.log
    /// 里留一行 <c>worker process ... exited with code 5</c>，而 <c>nginx -s reload</c> **返回 0**。
    /// 于是「命令成功 = 配置生效」是假等式——实测改端口后站点仍在旧端口上（netstat 无新端口、curl 不通）。
    /// 再加上"改域名/改根目录"本来就无法用端口判断是否生效（同端口一直在听），
    /// 与其用探针猜（猜错的代价是"报了成功但没生效"），不如直接重启：代价是 1–2s 中断，
    /// 换来的是"说改好了就是真改好了"。
    /// </para>
    /// </summary>
    /// <param name="server">服务器模块名。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task<OperationResult> ApplyConfigAsync(string server, CancellationToken ct)
    {
        var flag = new ModuleFlag(server);
        var runtime = _lifecycle.GetRuntimeState(flag);
        if (runtime is null)
            return Fail("app.service.notRunning", ApplicationStrings.ServiceNotRunning, server);

        var restart = await _lifecycle.RestartAsync(flag, runtime.Version, OperationSource.User, ct).ConfigureAwait(false);
        if (restart.Succeeded)
            _logger.Information("{Server} 已重启以加载新站点配置（版本 {Version}）", server, runtime.Version);
        return restart;
    }

    // ---- 内部实现 ----

    // 统一执行：单飞 → 解析运行中服务器 bin → 执行命令 → 退出码判定。
    private async Task<OperationResult> RunServerCommandAsync(
        string server, string[] args, string errorCode, string message, CancellationToken ct)
    {
        // 与启停共用 service:{flag} 单飞键（A3 仲裁），reload/校验不会与启停交错。
        using var releaser = await _gate.AcquireAsync("service:" + server, ct).ConfigureAwait(false);

        // 服务器须在运行（bin 路径从运行态的安装根解析）。
        var flag = new ModuleFlag(server);
        var runtime = _lifecycle.GetRuntimeState(flag);
        if (runtime is null)
            return Fail("app.service.notRunning", ApplicationStrings.ServiceNotRunning, server);

        var bin = ResolveBinary(flag, runtime.InstallPath);
        if (bin is null)
            return Fail("app.service.profileMissing", ApplicationStrings.ServiceProfileMissing, server);

        try
        {
            var result = await _executor.RunAsync(new CommandRequest
            {
                FileName = bin,
                Arguments = args,
                WorkingDirectory = runtime.InstallPath,
            }, ct).ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                var output = string.IsNullOrWhiteSpace(result.StandardError)
                    ? result.StandardOutput : result.StandardError;
                _logger.Warning("{Server} {Args} 退出码 {Code}: {Output}", server, string.Join(' ', args), result.ExitCode, output);
                return Fail(errorCode, message, server, output);
            }
            return OperationResult.Ok();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "{Server} {Args} 失败", server, string.Join(' ', args));
            return Fail(errorCode, message, server, ex.Message);
        }
    }

    // 解析运行中服务器的可执行入口：档案 binLayout[0] 的 {root} 替换为安装根。
    private string? ResolveBinary(ModuleFlag flag, string installRoot)
    {
        var profile = _profiles.TryResolve(flag);
        if (profile is null)
            return null;
        var section = _resolver.Resolve(profile, _platform, out _);
        return section is null ? null : ServiceBinPath.RenderExisting(installRoot, section.BinLayout);
    }

    private static OperationResult Fail(string code, string format, params object[] args)
        => OperationResult.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode(code),
            Message = string.Format(CultureInfo.CurrentCulture, format, args),
        });
}
