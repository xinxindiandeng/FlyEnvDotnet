using System.Collections.Concurrent;
using System.Threading.Channels;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Events;
using Serilog;

namespace FlyEnv.Application.Events;

/// <summary>
/// 领域事件总线契约（开发文档 A5 / 横切约定 §4）。
/// 背压：BoundedChannel（默认容量 4096，DropOldest），高吞吐日志流不阻塞发布方。
/// 语义：广播——同一事件的全部订阅者各自收到一份（A7/A12/X4 多消费方并存）。
/// </summary>
public interface IEventBus
{
    /// <summary>发布事件（按类型路由到全部订阅者）。</summary>
    /// <typeparam name="T">事件类型。</typeparam>
    /// <param name="event">事件。</param>
    /// <param name="ct">取消令牌。</param>
    Task PublishAsync<T>(T @event, CancellationToken ct) where T : DomainEvent;

    /// <summary>订阅某类型事件（返回取消订阅句柄）。</summary>
    /// <typeparam name="T">事件类型。</typeparam>
    /// <param name="handler">处理器。</param>
    /// <returns>订阅句柄（Dispose 取消）。</returns>
    IDisposable Subscribe<T>(Func<T, CancellationToken, Task> handler) where T : DomainEvent;
}

/// <summary>
/// 领域事件总线实现（A5 广播语义）。
/// 每订阅者独立 BoundedChannel（DropOldest）：发布方写全部通道，慢订阅者只丢自己的旧事件，
/// 不影响其他订阅者（决策：独立通道 vs 单通道竞争消费——竞争会偷走事件，广播是架构前提）。
/// 处理异常被捕获并记日志（不扩散到发布方）；订阅循环经后台任务登记（FLY1003）。
/// ponytail: 无订阅者时事件不缓冲（发布即丢）；需重放/持久化消费方走 A9 审计或快照中心。
/// </summary>
public sealed class EventBus : IEventBus
{
    private const int ChannelCapacity = 4096;

    /// <summary>订阅记录：独立通道（读循环在登记的后台任务里）。</summary>
    private sealed class Subscription : IDisposable
    {
        /// <summary>本订阅者的有界通道（DropOldest）。</summary>
        public required Channel<DomainEvent> Channel { get; init; }
        /// <summary>取消读循环。</summary>
        public required CancellationTokenSource Cts { get; init; }
        /// <summary>所属类型组的订阅表（Dispose 时自移除）。</summary>
        public required ConcurrentDictionary<Guid, Subscription> Peers { get; init; }
        /// <summary>本订阅标识。</summary>
        public required Guid Id { get; init; }

        public void Dispose()
        {
            Cts.Cancel();
            Peers.TryRemove(Id, out _);
        }
    }

    // 类型 → 订阅者表（广播扇出快照遍历）。
    private readonly ConcurrentDictionary<Type, ConcurrentDictionary<Guid, Subscription>> _subscribers = new();
    private readonly ILogger _logger;
    private readonly IBackgroundTaskRegistry _registry;

    /// <summary>构造事件总线。</summary>
    /// <param name="logger">结构化日志器（订阅异常记录）。</param>
    /// <param name="registry">后台任务登记（订阅循环经其登记，P10 FLY1003）。</param>
    public EventBus(ILogger logger, IBackgroundTaskRegistry registry)
    {
        _logger = logger;
        _registry = registry;
    }

    /// <inheritdoc />
    public Task PublishAsync<T>(T @event, CancellationToken ct) where T : DomainEvent
    {
        if (_subscribers.TryGetValue(typeof(T), out var subs))
        {
            // TryWrite + DropOldest：满时丢最旧且必定成功，发布方永不阻塞（横切约定 §4）。
            foreach (var sub in subs.Values)
                sub.Channel.Writer.TryWrite(@event);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IDisposable Subscribe<T>(Func<T, CancellationToken, Task> handler) where T : DomainEvent
    {
        var channel = Channel.CreateBounded<DomainEvent>(new BoundedChannelOptions(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        var cts = new CancellationTokenSource();
        var peers = _subscribers.GetOrAdd(typeof(T), _ => new ConcurrentDictionary<Guid, Subscription>());
        var sub = new Subscription { Channel = channel, Cts = cts, Peers = peers, Id = Guid.NewGuid() };
        peers[sub.Id] = sub;

        // 决策：订阅循环经后台任务登记（避免裸 Task.Run，FLY1002）；异常不杀死循环。
        _registry.RunTrackedAsync(async token =>
        {
            try
            {
                await foreach (var item in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        // 通道按 typeof(T) 分组写入，元素必为 T（构造保证）。
                        await handler((T)item, token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning(ApplicationStrings.EventHandlerFailed, typeof(T).Name, ex.Message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 取消订阅，正常退出。
            }
        }, "eventbus:" + typeof(T).Name, cts.Token);

        return sub;
    }
}
