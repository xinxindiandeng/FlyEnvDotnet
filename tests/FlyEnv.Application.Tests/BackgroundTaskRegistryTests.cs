using FluentAssertions;
using FlyEnv.Application.Concurrency;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 后台任务登记表契约（A14 / FLY1003）。
/// 重点是**登记与移除的竞态**：任务可能在登记完成前就结束，记录不能因此泄漏。
/// </summary>
public class BackgroundTaskRegistryTests
{
    [Fact(DisplayName = "快速完成的任务 → 记录被移除（不泄漏）")]
    public async Task FastCompletingTasks_AreRemoved()
    {
        var registry = new BackgroundTaskRegistry();

        // 1000 个同步立即完成的任务：这正是"先 Task.Run 再写字典"会泄漏的场景。
        for (var i = 0; i < 1000; i++)
            await registry.RunTrackedAsync(_ => Task.CompletedTask);

        registry.ActiveCount.Should().Be(0);
    }

    [Fact(DisplayName = "并发启动后等待全部 → 记录归零")]
    public async Task ConcurrentTasks_AllRemoved()
    {
        var registry = new BackgroundTaskRegistry();
        var tasks = Enumerable.Range(0, 200)
            .Select(_ => registry.RunTrackedAsync(async ct =>
            {
                await Task.Yield();
                await Task.Delay(1, ct);
            }))
            .ToArray();

        await Task.WhenAll(tasks);
        await registry.WaitAllAsync(TimeSpan.FromSeconds(5));

        registry.ActiveCount.Should().Be(0);
    }

    [Fact(DisplayName = "长任务在跑 → ActiveCount 为 1；完成后归零")]
    public async Task RunningTask_IsCountedThenRemoved()
    {
        var registry = new BackgroundTaskRegistry();
        var gate = new TaskCompletionSource();

        var task = registry.RunTrackedAsync(async _ => await gate.Task);

        registry.ActiveCount.Should().Be(1);
        gate.SetResult();
        await task;
        registry.ActiveCount.Should().Be(0);
    }

    [Fact(DisplayName = "已取消的令牌 → 返回取消任务且不留下记录")]
    public async Task PreCancelledToken_ReturnsCancelledWithoutLeak()
    {
        var registry = new BackgroundTaskRegistry();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var task = registry.RunTrackedAsync(_ => Task.CompletedTask, "x", cts.Token);

        await FluentActions.Awaiting(() => task).Should().ThrowAsync<OperationCanceledException>();
        registry.ActiveCount.Should().Be(0, "委托未执行，占位必须由登记器自己清掉");
    }

    [Fact(DisplayName = "CancelAll → 运行中的任务收到取消；重复取消不抛")]
    public async Task CancelAll_CancelsRunningAndIsIdempotent()
    {
        var registry = new BackgroundTaskRegistry();
        var started = new TaskCompletionSource();
        var observed = new TaskCompletionSource<bool>();

        var task = registry.RunTrackedAsync(async ct =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                observed.TrySetResult(true);
                throw;
            }
        });

        await started.Task;
        await registry.CancelAllAsync();
        await registry.CancelAllAsync(); // 第二次不应抛（CTS 可能已释放）

        (await observed.Task).Should().BeTrue();
        await FluentActions.Awaiting(() => task).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "任务抛异常 → 记录仍被移除（异常不阻断清理）")]
    public async Task FaultedTask_StillRemoved()
    {
        var registry = new BackgroundTaskRegistry();

        var task = registry.RunTrackedAsync(_ => throw new InvalidOperationException("boom"));

        await FluentActions.Awaiting(() => task).Should().ThrowAsync<InvalidOperationException>();
        registry.ActiveCount.Should().Be(0);
    }
}
