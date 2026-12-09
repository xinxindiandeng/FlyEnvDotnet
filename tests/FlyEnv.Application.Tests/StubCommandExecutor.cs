using System.Collections.Concurrent;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Application.Tests;

/// <summary>
/// Stub 命令执行器（测试共用）：不真起进程，记录调用次数与请求。
/// RunExitCode 可配（模拟 nginx -t / graceful 停止失败）。
/// IsProcessAlive 默认 true；ProcessAlive=false 可模拟「启动后秒退」（存活自检失败路径）。
/// WaitForExitAsync 默认挂起（进程常驻语义）；SignalExit() 触发退出 → 驱动协调器收尸。
/// </summary>
public sealed class StubCommandExecutor : ICommandExecutor
{
    /// <summary>Stub 执行器返回的固定 PID。</summary>
    public const int StubPid = 12345;

    /// <summary>SpawnTreeAsync 调用次数。</summary>
    public int SpawnCount;

    /// <summary>KillTreeAsync 调用次数。</summary>
    public int KillCount;

    /// <summary>RunAsync 调用次数。</summary>
    public int RunCount;

    /// <summary>RunAsync 返回的退出码（默认 0=成功；设非 0 模拟命令失败）。</summary>
    public int RunExitCode = 0;

    /// <summary>IsProcessAlive 返回值（默认 true=进程存活；设 false 模拟启动后秒退）。</summary>
    public bool ProcessAlive = true;

    /// <summary>
    /// 非 null 时 SpawnTreeAsync 把它写进 <see cref="CommandRequest.StderrTail"/>
    /// （模拟子进程秒退前往 stderr 打的那几行，如 nginx 的 <c>[emerg]</c>）。
    /// </summary>
    public string? SpawnStderr;

    /// <summary>true=每次 Spawn 返回递增 PID（模拟新旧进程不同 pid，测退出监视的 pid 精确移除）；默认 false 固定 StubPid。</summary>
    public bool UseIncrementingPids;

    /// <summary>
    /// 非 null 时 <see cref="SpawnTreeAsync"/> 抛出它：模拟「根本拉不起进程」
    /// （无执行权限 / 被安全软件拦 / 路径是目录）。真实实现里 Process.Start 也是同步抛。
    /// </summary>
    public Exception? SpawnException;

    /// <summary>
    /// 非 null 时 <see cref="KillTreeAsync"/> 抛出它：模拟「进程拒绝终止」
    /// （句柄被占用 / 权限不足）。停止路径必须如实失败，不能假装停掉了。
    /// </summary>
    public Exception? KillException;

    /// <summary>
    /// true=KillTreeAsync 内部触发该 pid 的退出信号（模拟「树杀把进程杀掉 → 退出监视随即醒来」）。
    /// 用于复现「停止路径正在收尾、退出监视同时醒来」的竞态。
    /// </summary>
    public bool SignalExitOnKill;

    /// <summary>
    /// 非 null 时 KillTreeAsync 在触发退出后挂起，直到测试放行。
    /// 目的是把「树杀进行中」这个窗口拉长，让退出监视**必然**先跑完 —— 否则竞态谁先谁后不确定，
    /// 用例会变成偶发（偶发通过的门禁等于没有门禁）。
    /// </summary>
    public TaskCompletionSource? KillGate;

    /// <summary>最后一次 Spawn 返回的 PID（UseIncrementingPids 时读取实际 pid）。</summary>
    public int LastSpawnedPid = StubPid;

    private int _pidSeq;

    /// <summary>最后一次 RunAsync 的请求（断言命令渲染用）。</summary>
    public CommandRequest? LastRunRequest;

    /// <summary>最后一次 SpawnTreeAsync 的请求（断言环境注入用）。</summary>
    public CommandRequest? LastSpawnRequest;

    // pid → 退出信号源（SpawnTreeAsync 时创建；SignalExit 触发，驱动 WaitForExitAsync 完成）。
    private readonly ConcurrentDictionary<int, TaskCompletionSource> _exitSources = new();

    /// <inheritdoc />
    public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref RunCount);
        LastRunRequest = request;
        return Task.FromResult(new CommandResult { ExitCode = RunExitCode });
    }

    /// <inheritdoc />
    public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref SpawnCount);
        if (SpawnException is not null)
            throw SpawnException;
        LastSpawnRequest = request;
        // 模拟「子进程往 stderr 说了句话」：只有给了收集器才写得进去，
        // 与真实实现同一语义（没有收集器时输出被排空丢弃）。
        if (SpawnStderr is not null)
            request.StderrTail?.Append(SpawnStderr.AsSpan());
        var pid = UseIncrementingPids ? StubPid + Interlocked.Increment(ref _pidSeq) : StubPid;
        LastSpawnedPid = pid;
        _exitSources[pid] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return Task.FromResult(pid);
    }

    /// <inheritdoc />
    public async Task KillTreeAsync(int pid, CancellationToken ct)
    {
        Interlocked.Increment(ref KillCount);
        if (KillException is not null)
            throw KillException;
        if (SignalExitOnKill)
            SignalExit(pid);
        if (KillGate is not null)
            await KillGate.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool IsProcessAlive(int pid) => ProcessAlive;

    /// <inheritdoc />
    public Task WaitForExitAsync(int pid, CancellationToken ct)
    {
        // 默认挂起（服务常驻语义）；进程从未 spawn → 视为已退出。
        if (!_exitSources.TryGetValue(pid, out var tcs))
            return Task.CompletedTask;
        return tcs.Task.WaitAsync(ct);
    }

    /// <summary>触发 StubPid 进程退出（完成 WaitForExitAsync → 协调器收尸广播 Crashed）。</summary>
    public void SignalExit(int pid = StubPid)
    {
        if (_exitSources.TryRemove(pid, out var tcs))
            tcs.TrySetResult();
    }

    /// <inheritdoc />
    public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();
}
