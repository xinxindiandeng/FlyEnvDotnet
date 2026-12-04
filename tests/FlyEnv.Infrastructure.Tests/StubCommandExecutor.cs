using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 可控命令执行器（测试桩）：返回预设 CommandResult，供 VersionProbe 等注入。
/// </summary>
internal sealed class StubCommandExecutor : ICommandExecutor
{
    /// <summary>预设结果（每次 RunAsync 返回）。</summary>
    public CommandResult Result { get; set; } = new();

    /// <summary>IsProcessAlive 返回值（默认 true）。</summary>
    public bool ProcessAlive { get; set; } = true;

    /// <inheritdoc />
    public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
        => Task.FromResult(Result);

    /// <inheritdoc />
    public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct) => Task.FromResult(1);

    /// <inheritdoc />
    public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public bool IsProcessAlive(int pid) => ProcessAlive;

    /// <inheritdoc />
    public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    /// <inheritdoc />
    public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();
}
