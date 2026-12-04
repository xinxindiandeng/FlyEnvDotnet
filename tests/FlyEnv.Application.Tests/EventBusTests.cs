using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Core.Events;
using Serilog;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 领域事件总线（EventBus）契约：按类型路由的 BoundedChannel，
/// 满时 DropOldest 保证发布方不被背压阻塞（开发文档 A5 / 横切约定 §4）。
/// </summary>
public class EventBusTests
{
    private sealed record TestEvent : DomainEvent
    {
        public int Seq { get; init; }
    }

    [Fact]
    public async Task Publish_delivers_each_event_to_active_subscriber()
    {
        var bus = new EventBus(new LoggerConfiguration().CreateLogger(), new BackgroundTaskRegistry());
        var received = new System.Collections.Concurrent.ConcurrentBag<TestEvent>();
        using var _ = bus.Subscribe<TestEvent>(async (e, ct) =>
        {
            received.Add(e);
            await Task.Yield();
        });

        for (var i = 0; i < 20; i++)
            await bus.PublishAsync(new TestEvent { Seq = i }, default);

        await Task.Delay(200); // 给订阅循环消费时间
        received.Count.Should().Be(20);
    }

    [Fact]
    public async Task Publish_delivers_to_every_subscriber_broadcast()
    {
        // 广播语义（A5）：同一事件的全部订阅者各自收到一份（A7/A12 多消费方并存的前提）。
        var bus = new EventBus(new LoggerConfiguration().CreateLogger(), new BackgroundTaskRegistry());
        var first = new System.Collections.Concurrent.ConcurrentBag<TestEvent>();
        var second = new System.Collections.Concurrent.ConcurrentBag<TestEvent>();
        using var _ = bus.Subscribe<TestEvent>((e, _) => { first.Add(e); return Task.CompletedTask; });
        using var __ = bus.Subscribe<TestEvent>((e, _) => { second.Add(e); return Task.CompletedTask; });

        for (var i = 0; i < 5; i++)
            await bus.PublishAsync(new TestEvent { Seq = i }, default);

        await Task.Delay(200); // 给订阅循环消费时间
        first.Count.Should().Be(5);
        second.Count.Should().Be(5);
    }

    [Fact]
    public async Task DropOldest_keeps_publisher_unblocked_and_drops_oldest_when_subscriber_stuck()
    {
        var bus = new EventBus(new LoggerConfiguration().CreateLogger(), new BackgroundTaskRegistry());
        const int published = 10_000;
        const int capacity = 4096; // 每订阅者 BoundedChannel 容量（DropOldest）

        // 订阅者卡住（处理器阻塞）：通道填满后 DropOldest 丢最旧。
        var gate = new SemaphoreSlim(0);
        var received = 0;
        using var sub = bus.Subscribe<TestEvent>(async (_, _) =>
        {
            Interlocked.Increment(ref received);
            await gate.WaitAsync();
        });

        var publishTask = Task.Run(async () =>
        {
            for (var i = 0; i < published; i++)
                await bus.PublishAsync(new TestEvent { Seq = i }, default);
        });

        var finished = await Task.WhenAny(publishTask, Task.Delay(TimeSpan.FromSeconds(10)));
        finished.Should().Be(publishTask, "发布方不应被 10s 超时阻断（背压未阻塞生产者）");
        await publishTask;

        // 放行消费：最终收到 ≤ capacity+1 条（1 条卡在处理器 + 通道容量 4096；最旧被丢）。
        gate.Release(published);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        var settled = 0;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
            settled = Volatile.Read(ref received);
            if (settled == capacity || settled == capacity + 1)
                break;
        }

        settled.Should().BeInRange(capacity, capacity + 1, "满时丢弃最旧，仅保留最近 capacity 个");
        settled.Should().BeLessThan(published, "部分事件因背压被丢弃");
    }
}
