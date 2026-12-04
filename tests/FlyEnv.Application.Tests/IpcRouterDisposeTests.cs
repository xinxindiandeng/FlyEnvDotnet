using System.Threading;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Ipc;

namespace FlyEnv.Application.Tests;

/// <summary>
/// IPC 路由关停回归：<see cref="IpcRouter.DisposeAsync"/> 不得依赖调用线程的同步上下文。
/// 背景（2026-11-30 实际故障）：该方法是 async + 裸 <c>await Task.Yield()</c>，在
/// "Avalonia 消息泵已退出、主线程同步等待关停"时把续体排到永不泵消息的 Dispatcher 上，
/// 表现为窗口已关闭但进程常驻。本用例用一个"只收不泵"的同步上下文复现该前提：
/// 若关停再次捕获上下文，同步等待会超时红灯。
/// </summary>
public sealed class IpcRouterDisposeTests
{
    // 模拟已退出的 UI 消息泵：Post 收下回调但永不执行。
    private sealed class NonPumpingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // 刻意丢弃：等价于 Dispatcher 已停止泵消息。
        }
    }

    [Fact(DisplayName = "关停：DisposeAsync 在同步上下文不泵消息时仍能完成（不捕获上下文）")]
    public void DisposeAsync_CompletesOnNonPumpingSynchronizationContext()
    {
        var router = new IpcRouter("flyenv-test-" + Guid.NewGuid().ToString("N"), new BackgroundTaskRegistry());

        Exception? failure = null;
        var worker = new Thread(() =>
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new NonPumpingSynchronizationContext());
            try
            {
                // 同步等待：若续体被排到不泵消息的上下文，这里会超时。
                var completed = router.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
                if (!completed)
                    failure = new TimeoutException("DisposeAsync 未在 5s 内完成：疑似再次捕获了同步上下文");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        })
        {
            IsBackground = true,
        };

        worker.Start();
        worker.Join(TimeSpan.FromSeconds(10)).Should().BeTrue("关停线程必须在超时内结束，否则视为死锁");

        failure.Should().BeNull();
    }
}
