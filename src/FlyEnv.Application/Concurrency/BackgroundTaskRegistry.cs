using System.Collections.Concurrent;
using System.Threading;
using FlyEnv.Core.Concurrency;

namespace FlyEnv.Application.Concurrency;

/// <summary>
/// 后台任务登记实现（开发文档 A14 / 编程规范 §7 FLY1003）。
/// 所有 Task.Run/后台工作须经此登记，便于统一取消与关停对账（验收清单 6）。
/// 注：Task.Run 仅出现于本方法内，X7 红线分析仪对 RunTrackedAsync 内部豁免。
/// </summary>
public sealed class BackgroundTaskRegistry : IBackgroundTaskRegistry
{
    // 决策：用链接 CTS 传播外部取消；任务完成自动移除，避免泄漏。
    private readonly ConcurrentDictionary<Guid, (Task Task, CancellationTokenSource Cts)> _tasks = new();

    /// <inheritdoc />
    public int ActiveCount => _tasks.Count;

    /// <inheritdoc />
    public Task RunTrackedAsync(Func<CancellationToken, Task> work, string? name = null, CancellationToken ct = default)
    {
        if (work is null)
            throw new ArgumentNullException(nameof(work));

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var id = Guid.NewGuid();

        // 已取消：Task.Run 不会执行委托，其 finally 也就不会跑 → 必须在这里自己清掉占位。
        if (cts.IsCancellationRequested)
        {
            var token = cts.Token; // 必须在 Dispose 前取出（Dispose 后访问 Token 会抛）。
            cts.Dispose();
            return Task.FromCanceled(token);
        }

        // 先占位再启动：任务可能瞬间完成，其 finally 里的 TryRemove 必须能找到这条记录。
        // 反过来（先 Task.Run、后写字典）会留下一条永不删除的记录，ActiveCount 单调上涨。
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tasks[id] = (gate.Task, cts);

        // 仅此处使用 Task.Run（登记器内部），符合 P10/FLY1003。
        // ⚠ 不要把 cts.Token 传给 Task.Run：令牌在委托开始执行前就被取消时，Task.Run 会直接
        // 返回 Canceled 任务而**不执行委托**，于是 finally 里的 TryRemove 永远不跑 ——
        // 记录泄漏、ActiveCount 长期不归零（实测：200 个任务并发 CancelAll 后残留 199 条）。
        // 改为让委托一定进入，由 work(cts.Token) 观察取消并抛 OperationCanceledException，
        // 外部看到的仍是取消任务，且清理必然执行。
        var task = Task.Run(async () =>
        {
            try
            {
                await work(cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _tasks.TryRemove(id, out _);
                cts.Dispose();
                gate.TrySetResult();
            }
        });

        return task;
    }

    /// <inheritdoc />
    public Task CancelAllAsync()
    {
        foreach (var (_, cts) in _tasks.Values)
        {
            // 任务可能刚完成并释放了 CTS：取消已释放的源会抛 ObjectDisposedException，按"已完成"忽略。
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task WaitAllAsync(TimeSpan timeout)
    {
        if (_tasks.IsEmpty)
            return;

        var all = _tasks.Values.Select(static v => v.Task).ToArray();
        // 决策：等待全部或在超时内返回（关停对账，默认 5s，验收清单 6）。
        await Task.WhenAny(Task.WhenAll(all), Task.Delay(timeout)).ConfigureAwait(false);
    }
}
