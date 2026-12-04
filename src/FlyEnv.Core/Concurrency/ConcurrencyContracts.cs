namespace FlyEnv.Core.Concurrency;

/// <summary>
/// 键控锁契约（开发文档 C6 / 编程规范 §7 FLY1007）。
/// 按 key 串行化同资源操作（如 ModuleQueues 按 ModuleFlag），禁止 lock 跨 await。
/// </summary>
public interface IKeyedLock
{
    /// <summary>
    /// 获取指定键的锁（异步，支持取消）。
    /// </summary>
    /// <param name="key">锁键（如模块标识名）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>释放锁的句柄（using 即可释放）。</returns>
    ValueTask<IDisposable> AcquireAsync(string key, CancellationToken ct);
}

/// <summary>
/// 后台任务登记契约（开发文档 C6 / A14 / 编程规范 §7 FLY1003）。
/// 所有 Task.Run/后台工作须经此登记，便于统一取消与关停对账。
/// </summary>
public interface IBackgroundTaskRegistry
{
    /// <summary>
    /// 登记并运行一个后台任务（禁止裸 Task.Run，FLY1003）。
    /// </summary>
    /// <param name="work">异步工作体（接收取消令牌）。</param>
    /// <param name="name">任务名（诊断/审计）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>任务完成。</returns>
    Task RunTrackedAsync(Func<CancellationToken, Task> work, string? name = null, CancellationToken ct = default);

    /// <summary>取消全部已登记任务。</summary>
    /// <returns>取消完成。</returns>
    Task CancelAllAsync();

    /// <summary>
    /// 等待全部任务在超时内完成（关停对账，默认 5s）。
    /// </summary>
    /// <param name="timeout">超时。</param>
    /// <returns>等待完成。</returns>
    Task WaitAllAsync(TimeSpan timeout);

    /// <summary>当前活动任务数。</summary>
    int ActiveCount { get; }
}

/// <summary>
/// 操作上下文：跨调用链传递的追踪标识（开发文档 C6 / A9 审计）。
/// 经 AsyncLocal 传播；不可变值对象。
/// </summary>
public sealed record OperationContext
{
    /// <summary>追踪标识（全局唯一）。</summary>
    public string TraceId { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>开始时间（UTC）。</summary>
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;

    // AsyncLocal 持有当前上下文；未设置时回落 Default（避免空引用）。
    private static readonly AsyncLocal<OperationContext?> _current = new();

    /// <summary>默认上下文（无追踪时）。</summary>
    public static OperationContext Default { get; } = new();

    /// <summary>当前上下文（未设置返回 Default）。</summary>
    public static OperationContext Current
    {
        get => _current.Value ?? Default;
        set => _current.Value = value;
    }

    /// <summary>
    /// 生成带新追踪号（保留开始时间）的上下文。
    /// </summary>
    /// <param name="traceId">新追踪号。</param>
    /// <returns>新上下文。</returns>
    public OperationContext WithTrace(string traceId) => this with { TraceId = traceId };
}
