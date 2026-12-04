using FlyEnv.Infrastructure;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Application.Execution;

/// <summary>当前进程的提权状态。</summary>
public enum ElevationStatus
{
    /// <summary>已是管理员（无需再提权）。</summary>
    Elevated,

    /// <summary>可提权但当前未提权（执行时会弹 UAC）。</summary>
    NotElevated,

    /// <summary>平台不支持单次提权（Linux/macOS，或身份查询失败）。</summary>
    Unsupported,
}

/// <summary>
/// 提权执行结果（<see cref="Outcome"/> 与普通执行同构，便于上层统一回显）。
/// </summary>
public sealed record ElevatedRunResult
{
    /// <summary>执行结果（取消/失败时 ExitCode=-1，原因在 StandardError）。</summary>
    public CommandResult Outcome { get; init; } = new();

    /// <summary>spawn 模式下的子进程 PID（0=不适用/未启动）。</summary>
    public int Pid { get; init; }

    /// <summary>是否因用户在 UAC 点"否"而取消（区别于程序错误）。</summary>
    public bool Canceled { get; init; }
}

/// <summary>
/// 单次提权执行契约（isSudo）。
/// </summary>
/// <remarks>
/// 与 <see cref="ICommandExecutor"/> 的分工：后者"以当前权限执行"，本契约"请求系统提权后执行"。
/// 调用方必须先查 <see cref="Status"/>——
/// <list type="bullet">
/// <item><see cref="ElevationStatus.Elevated"/>：直接走 <see cref="ICommandExecutor"/>，不要白弹一次 UAC；</item>
/// <item><see cref="ElevationStatus.Unsupported"/>：给可读提示，不要静默失败。</item>
/// </list>
/// </remarks>
public interface IElevationService
{
    /// <summary>当前进程的提权状态（实现应缓存；进程生命周期内不变）。</summary>
    ElevationStatus Status { get; }

    /// <summary>以管理员身份执行命令并等待退出（捕获输出与退出码）。</summary>
    /// <param name="request">命令请求（参数数组，不经 shell）。</param>
    /// <param name="ct">取消令牌（取消=放弃等待，不留提权进程）。</param>
    /// <returns>执行结果。</returns>
    Task<ElevatedRunResult> RunElevatedAsync(CommandRequest request, CancellationToken ct);

    /// <summary>以管理员身份拉起进程（不等待退出），回传 PID 供后续停止。</summary>
    /// <param name="request">命令请求。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>结果（<see cref="ElevatedRunResult.Pid"/> 为根进程 PID）。</returns>
    Task<ElevatedRunResult> SpawnElevatedAsync(CommandRequest request, CancellationToken ct);

    /// <summary>
    /// 以管理员身份重新启动当前应用（降级路径：UAC 被策略禁用、或标准用户账户无法单次提权时）。
    /// </summary>
    /// <returns>true=已拉起提权实例（调用方应尽快退出当前实例）；false=未拉起（已提权/不支持/用户取消）。</returns>
    /// <remarks>
    /// 只负责"拉起"，不负责退出当前进程——退出涉及 UI 生命周期与未保存编辑，
    /// 属组合根/界面职责（见 Ui 层的重启回调）。
    /// </remarks>
    bool TryRestartElevated();
}

/// <summary>
/// 不支持的平台实现（Linux/macOS）：状态恒为 <see cref="ElevationStatus.Unsupported"/>，
/// 执行直接返回可读错误而不抛——调用方不该为"平台差异"写 try/catch。
/// </summary>
public sealed class UnsupportedElevationService : IElevationService
{
    /// <inheritdoc />
    public ElevationStatus Status => ElevationStatus.Unsupported;

    /// <inheritdoc />
    public Task<ElevatedRunResult> RunElevatedAsync(CommandRequest request, CancellationToken ct)
        => Task.FromResult(Unsupported());

    /// <inheritdoc />
    public Task<ElevatedRunResult> SpawnElevatedAsync(CommandRequest request, CancellationToken ct)
        => Task.FromResult(Unsupported());

    /// <inheritdoc />
    public bool TryRestartElevated() => false;

    private static ElevatedRunResult Unsupported() => new()
    {
        Outcome = new CommandResult
        {
            ExitCode = -1,
            StandardError = InfrastructureStrings.ElevationUnsupported,
        },
    };
}
