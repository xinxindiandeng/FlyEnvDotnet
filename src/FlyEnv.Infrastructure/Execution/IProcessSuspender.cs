namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 挂起/恢复结果（失败时带原因，供上层如实上报而不是笼统「暂停失败」）。
/// </summary>
public readonly record struct SuspensionResult
{
    /// <summary>是否成功。</summary>
    public bool Succeeded { get; init; }

    /// <summary>失败原因（Succeeded=true 时为 null）。</summary>
    public string? Error { get; init; }

    /// <summary>成功结果。</summary>
    public static SuspensionResult Ok() => new() { Succeeded = true };

    /// <summary>失败结果。</summary>
    /// <param name="error">失败原因。</param>
    public static SuspensionResult Fail(string error) => new() { Succeeded = false, Error = error };
}

/// <summary>
/// 进程挂起/恢复契约（暂停服务用）。
///
/// 语义边界（重要）：挂起 ≠ 停止。挂起后进程仍在、PID 不变、内存状态完整，
/// 只是不再被调度；因此<b>监听端口仍然被占</b>。恢复后进程从原处继续，
/// 不会重新读配置、不会重建连接池——这正是「暂停」与「重启」的区别所在。
/// 调用方必须按这个语义展示状态（Paused 不是 Stopped），否则用户会以为端口已经空出来了。
/// </summary>
public interface IProcessSuspender
{
    /// <summary>
    /// 挂起指定进程（Windows: NtSuspendProcess；Unix: SIGSTOP）。
    /// </summary>
    /// <param name="pid">目标进程 PID。</param>
    /// <returns>结果（进程不存在/无权限时失败并带原因）。</returns>
    SuspensionResult Suspend(int pid);

    /// <summary>
    /// 恢复指定进程（Windows: NtResumeProcess；Unix: SIGCONT）。
    /// </summary>
    /// <param name="pid">目标进程 PID。</param>
    /// <returns>结果（进程不存在/无权限时失败并带原因）。</returns>
    SuspensionResult Resume(int pid);
}
