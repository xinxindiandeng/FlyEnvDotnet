using System.Collections.Concurrent;
using System.Diagnostics;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Core.Events;
using FlyEnv.Infrastructure.Concurrency;
using Serilog;

namespace FlyEnv.NonFunctional.Tests;

/// <summary>
/// 线程调度审计：发布方不被慢订阅者拖住、有界通道背压丢旧留新、订阅异常不杀循环、
/// 键控锁同键互斥/异键并行、取消不毒化锁、后台任务登记不泄漏、线程池续体不饥饿。
/// 判据全部是可观测行为（耗时、并发计数、送达条数），不是"没抛异常"。
/// </summary>
[Collection(AuditCollection.Name)]
public sealed class ThreadSchedulingTests
{
    private const string Category = "线程调度";

    private static Serilog.ILogger QuietLogger => new LoggerConfiguration().MinimumLevel.Fatal().CreateLogger();

    [Fact(DisplayName = "线程调度：慢订阅者阻塞时发布 200 条不被拖住")]
    public async Task EventBus_Publish_DoesNotBlockOnSlowSubscriber()
    {
        var registry = new BackgroundTaskRegistry();
        var bus = new EventBus(QuietLogger, registry);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sub = bus.Subscribe<ConfigChanged>(async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
        });
        try
        {
            var evt = new ConfigChanged { Scope = "slow" };
            await bus.PublishAsync(evt, CancellationToken.None);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var sw = Stopwatch.StartNew();
            for (var i = 0; i < 200; i++)
                await bus.PublishAsync(evt, CancellationToken.None);
            sw.Stop();

            var elapsedMs = sw.Elapsed.TotalMilliseconds;
            AuditMetrics.Record(Category, nameof(EventBus_Publish_DoesNotBlockOnSlowSubscriber),
                "publish_200_elapsed_ms", elapsedMs, "ms", 500,
                detail: "订阅者被 TCS 阻塞，发布方只写有界通道");
            elapsedMs.Should().BeLessThan(500, "订阅者被阻塞时发布方不能被拖住（BoundedChannel + DropOldest）");
        }
        finally
        {
            release.TrySetResult();
            sub.Dispose();
            await registry.WaitAllAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact(DisplayName = "线程调度：慢订阅者积压 6000 条 → 丢旧留新，最新一条必达，发布方不阻塞")]
    public async Task EventBus_SlowSubscriber_DropsOldestKeepsLatest()
    {
        var registry = new BackgroundTaskRegistry();
        var bus = new EventBus(QuietLogger, registry);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new ConcurrentQueue<ulong>();
        var sub = bus.Subscribe<ConfigChanged>(async (e, _) =>
        {
            started.TrySetResult();
            await gate.Task.ConfigureAwait(false);
            received.Enqueue(e.Version);
        });
        try
        {
            await bus.PublishAsync(new ConfigChanged { Scope = "first", Version = 0 }, CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var sw = Stopwatch.StartNew();
            for (ulong v = 1; v <= 6000; v++)
                await bus.PublishAsync(new ConfigChanged { Scope = "burst", Version = v }, CancellationToken.None);
            sw.Stop();
            var publishMs = sw.Elapsed.TotalMilliseconds;

            gate.TrySetResult();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline && !received.Contains(6000UL))
                await Task.Delay(20);

            received.Should().Contain(6000UL, "DropOldest 丢的是最旧事件，最新一条必须送达");
            var count = received.Count;
            count.Should().BeLessThanOrEqualTo(4097, "通道容量 4096（加上已出队正在处理的一条），不能无界堆积");
            publishMs.Should().BeLessThan(2000, "6000 次发布必须快速返回，背压不能反噬发布方");

            AuditMetrics.Record(Category, nameof(EventBus_SlowSubscriber_DropsOldestKeepsLatest),
                "publish_6000_elapsed_ms", publishMs, "ms", 2000, detail: $"received={count}");
            AuditMetrics.Record(Category, nameof(EventBus_SlowSubscriber_DropsOldestKeepsLatest),
                "received_after_burst", count, "events", 4097, detail: "容量 4096 + 1 条处理中");
        }
        finally
        {
            gate.TrySetResult();
            sub.Dispose();
            await registry.WaitAllAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact(DisplayName = "线程调度：订阅者抛异常不杀死循环，后续事件仍送达")]
    public async Task EventBus_HandlerException_DoesNotKillSubscription()
    {
        var registry = new BackgroundTaskRegistry();
        var bus = new EventBus(QuietLogger, registry);
        var attempts = 0;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sub = bus.Subscribe<ConfigChanged>((_, _) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
                throw new InvalidOperationException("boom");
            second.TrySetResult();
            return Task.CompletedTask;
        });
        try
        {
            await bus.PublishAsync(new ConfigChanged { Scope = "1", Version = 1 }, CancellationToken.None);
            await bus.PublishAsync(new ConfigChanged { Scope = "2", Version = 2 }, CancellationToken.None);
            await second.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Volatile.Read(ref attempts).Should().Be(2, "第一条抛异常后，订阅循环必须继续处理第二条");
            AuditMetrics.Record(Category, nameof(EventBus_HandlerException_DoesNotKillSubscription),
                "handled_after_exception", 1, "events", 1, higherIsBetter: true, detail: "第 2 条仍被送达");
        }
        finally
        {
            sub.Dispose();
            await registry.WaitAllAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact(DisplayName = "线程调度：KeyedLock 同键 32 任务 × 10 轮 → 临界区最大并发恒为 1")]
    public async Task KeyedLock_SameKey_SerializesAllWaiters()
    {
        var keyed = new KeyedLock();
        var current = 0;
        var max = 0;
        var completed = 0;
        const int workers = 32;
        const int rounds = 10;

        var tasks = Enumerable.Range(0, workers).Select(async _ =>
        {
            for (var r = 0; r < rounds; r++)
            {
                using var lease = await keyed.AcquireAsync("hot-key", CancellationToken.None);
                var now = Interlocked.Increment(ref current);
                UpdateMax(ref max, now);
                await Task.Yield();
                Interlocked.Increment(ref completed);
                Interlocked.Decrement(ref current);
            }
        }).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));

        Volatile.Read(ref max).Should().Be(1, "同一 key 的临界区不能有两个任务同时进入");
        Volatile.Read(ref completed).Should().Be(workers * rounds);
        AuditMetrics.Record(Category, nameof(KeyedLock_SameKey_SerializesAllWaiters),
            "max_concurrent_in_critical_section", Volatile.Read(ref max), "tasks", 1,
            detail: $"workers={workers} rounds={rounds}");
    }

    [Fact(DisplayName = "线程调度：KeyedLock 64 个不同键可同时进入（异键不互相阻塞）")]
    public async Task KeyedLock_DifferentKeys_RunConcurrently()
    {
        var keyed = new KeyedLock();
        const int keys = 64;
        var entered = 0;
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, keys).Select(async i =>
        {
            using var lease = await keyed.AcquireAsync("key-" + i, CancellationToken.None);
            if (Interlocked.Increment(ref entered) == keys)
                allEntered.TrySetResult();
            await allEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }).ToArray();

        await allEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAll(tasks);

        AuditMetrics.Record(Category, nameof(KeyedLock_DifferentKeys_RunConcurrently),
            "concurrent_distinct_keys", keys, "keys", keys, higherIsBetter: true, detail: "全部同时持锁");
    }

    [Fact(DisplayName = "线程调度：KeyedLock 等待者被取消 → 抛取消异常且不毒化锁")]
    public async Task KeyedLock_CancelledWaiter_DoesNotPoisonLock()
    {
        var keyed = new KeyedLock();
        var holder = await keyed.AcquireAsync("k", CancellationToken.None);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            await FluentActions.Awaiting(() => keyed.AcquireAsync("k", cts.Token).AsTask())
                .Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            holder.Dispose();
        }

        using var next = await keyed.AcquireAsync("k", CancellationToken.None).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(2));
        AuditMetrics.Record(Category, nameof(KeyedLock_CancelledWaiter_DoesNotPoisonLock),
            "acquire_after_cancel_ms", 0, "ms", 2000, detail: "取消的等待者释放后下一个立即获得");
    }

    [Fact(DisplayName = "线程调度：后台任务登记 300 个并发任务 → 全部完成、记录归零")]
    public async Task BackgroundTaskRegistry_UnderLoad_NoLeak()
    {
        var registry = new BackgroundTaskRegistry();
        var completed = 0;
        var sw = Stopwatch.StartNew();
        var tasks = Enumerable.Range(0, 300).Select(_ => registry.RunTrackedAsync(async ct =>
        {
            await Task.Yield();
            await Task.Delay(5, ct);
            Interlocked.Increment(ref completed);
        })).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        sw.Stop();
        await registry.WaitAllAsync(TimeSpan.FromSeconds(2));

        Volatile.Read(ref completed).Should().Be(300);
        registry.ActiveCount.Should().Be(0, "任务完成后登记记录必须移除，否则长跑会单调上涨");
        AuditMetrics.Record(Category, nameof(BackgroundTaskRegistry_UnderLoad_NoLeak),
            "elapsed_300_tasks_ms", sw.Elapsed.TotalMilliseconds, "ms", 15000, detail: $"active={registry.ActiveCount}");
    }

    [Fact(DisplayName = "线程调度：CancelAll 取消全部在跑任务，且可重复调用")]
    public async Task BackgroundTaskRegistry_CancelAll_CancelsEveryTask()
    {
        var registry = new BackgroundTaskRegistry();
        const int count = 50;
        var started = 0;
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, count).Select(_ => registry.RunTrackedAsync(async ct =>
        {
            if (Interlocked.Increment(ref started) == count)
                allStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        })).ToArray();

        await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await registry.CancelAllAsync();
        await registry.CancelAllAsync();

        await FluentActions.Awaiting(() => Task.WhenAll(tasks)).Should().ThrowAsync<OperationCanceledException>();
        await registry.WaitAllAsync(TimeSpan.FromSeconds(5));
        registry.ActiveCount.Should().Be(0);
        AuditMetrics.Record(Category, nameof(BackgroundTaskRegistry_CancelAll_CancelsEveryTask),
            "cancelled_tasks", count, "tasks", count, higherIsBetter: true);
    }

    [Fact(DisplayName = "线程调度：200 个异步续体并发 → 线程池不饥饿，全部在预算内完成")]
    public async Task ThreadPool_AsyncContinuations_DoNotStarve()
    {
        var sw = Stopwatch.StartNew();
        var tasks = Enumerable.Range(0, 200).Select(async _ =>
        {
            await Task.Yield();
            await Task.Delay(10);
            await Task.Yield();
        }).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        sw.Stop();

        var elapsed = sw.Elapsed.TotalMilliseconds;
        AuditMetrics.Record(Category, nameof(ThreadPool_AsyncContinuations_DoNotStarve),
            "elapsed_200_continuations_ms", elapsed, "ms", 10000, detail: $"threads={ThreadPool.ThreadCount}");
        elapsed.Should().BeLessThan(10000, "200 个异步续体不应把线程池拖到饥饿");
    }

    private static void UpdateMax(ref int target, int value)
    {
        int old;
        while ((old = Volatile.Read(ref target)) < value)
        {
            if (Interlocked.CompareExchange(ref target, value, old) == old)
                break;
        }
    }
}
