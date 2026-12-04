using System.Collections.Concurrent;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Core.Events;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Monitoring;
using Serilog;

namespace FlyEnv.Application.Monitoring;

/// <summary>
/// 日志激增监控（开发文档 A12 日志激增行 / P4 结转 #6，P5 步骤 0）。
/// 订阅 ServiceStatusChanged 维护 tail 计划（未运行零开销，同 A7 约定）；
/// 每 Tick 拉取增量 → 错误行时间窗计数 → 阈值边沿触发 ServiceAlerted(logSurge) + A9 审计。
/// 防风暴：边沿触发（已告警不重复）+ 滞回解除（降到阈值半数以下才重新武装）。
/// 边界：只告警不处置（A12 矩阵规定）；完整原文不落库（定位入口走日志尾部）。
/// </summary>
public sealed class LogSurgeMonitor : IDisposable
{
    /// <summary>每模块 tail 状态：观察器 + 窗口内错误行时间戳 + 告警边沿。</summary>
    private sealed class WatchState
    {
        /// <summary>tail 观察器（本类驱动 PumpOnceAsync，不用其内部 RunAsync）。</summary>
        public readonly LogTailWatcher Watcher;
        /// <summary>窗口内错误行时间戳（滑动窗口计数源）。</summary>
        public readonly Queue<DateTimeOffset> Hits = new();
        /// <summary>已告警（true=边沿闭合，降回滞回线以下才重新武装）。</summary>
        public bool Alerted;

        public WatchState(LogTailWatcher watcher) => Watcher = watcher;
    }

    /// <summary>默认窗口（30s 内 N 条错误行即激增）。</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<ModuleFlag, WatchState> _watches = new();
    private readonly IEventBus _events;
    private readonly IAuditSink _audit;
    private readonly ILogger _logger;
    private readonly Func<ModuleFlag, string?> _logFileResolver;
    private readonly IDisposable _subscription;
    private readonly TimeSpan _window;
    private readonly int _threshold;
    private readonly int _rearmBelow;
    private long _eventVersion;

    /// <summary>构造日志激增监控。</summary>
    /// <param name="events">事件总线（状态入 / 告警出）。</param>
    /// <param name="audit">审计（激增告警/恢复留痕，A9）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="logFileResolver">模块日志文件定位（null=无日志可监控；组合根按目录约定解析）。</param>
    /// <param name="window">滑动窗口（默认 30s）。</param>
    /// <param name="threshold">窗口内错误行阈值（默认 20）。</param>
    public LogSurgeMonitor(
        IEventBus events, IAuditSink audit, ILogger logger,
        Func<ModuleFlag, string?> logFileResolver,
        TimeSpan? window = null, int threshold = 20)
    {
        _events = events;
        _audit = audit;
        _logger = logger;
        _logFileResolver = logFileResolver;
        _window = window ?? DefaultWindow;
        _threshold = Math.Max(1, threshold);
        _rearmBelow = Math.Max(1, _threshold / 2);

        // 计划维护：Running/Adopted → 建 tail；其余 → 摘除（零开销，同 A7）。
        _subscription = events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            if (e.State is ServiceRunState.Running or ServiceRunState.Adopted)
                EnsureWatch(e.Flag);
            else
                RemoveWatch(e.Flag);
            return Task.CompletedTask;
        });
    }

    /// <summary>当前 tail 计划数（诊断/测试）。</summary>
    public int WatchCount => _watches.Count;

    /// <summary>注册/刷新 tail 计划（测试与手动登记入口；生产由状态事件驱动）。</summary>
    public void EnsureWatch(ModuleFlag flag)
    {
        var file = _logFileResolver(flag);
        if (file is null)
            return; // 无日志约定：不监控（不是错误）。
        _watches.GetOrAdd(flag, _ => new WatchState(new LogTailWatcher(file)));
    }

    /// <summary>摘除 tail 计划（服务停止 → 零开销）。</summary>
    public void RemoveWatch(ModuleFlag flag) => _watches.TryRemove(flag, out _);

    /// <summary>
    /// 单轮调度：拉增量 → 窗口计数 → 边沿告警/滞回解除。防重入由 RunAsync 的单循环保证。
    /// </summary>
    public async Task TickAsync(CancellationToken ct)
    {
        foreach (var (flag, state) in _watches)
        {
            await state.Watcher.PumpOnceAsync(ct).ConfigureAwait(false);
            foreach (var _ in state.Watcher.DrainMatched())
                state.Hits.Enqueue(DateTimeOffset.UtcNow);

            // 剪除窗口外时间戳（滑动窗口）。
            var cutoff = DateTimeOffset.UtcNow - _window;
            while (state.Hits.Count > 0 && state.Hits.Peek() < cutoff)
                state.Hits.Dequeue();

            if (!state.Alerted && state.Hits.Count >= _threshold)
                await AlertAsync(flag, state).ConfigureAwait(false);
            else if (state.Alerted && state.Hits.Count <= _rearmBelow)
                await RearmAsync(flag, state).ConfigureAwait(false);
        }
    }

    /// <summary>常驻调度循环（PeriodicTimer 1s 驱动；组合根经 registry 拉起）。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            await TickAsync(ct).ConfigureAwait(false);
    }

    /// <summary>实现 IDisposable：取消事件订阅。</summary>
    public void Dispose() => _subscription.Dispose();

    // 激增边沿：广播告警（X4 告警流可见）+ 审计 + 日志。
    private async Task AlertAsync(ModuleFlag flag, WatchState state)
    {
        state.Alerted = true;
        var version = (ulong)System.Threading.Interlocked.Increment(ref _eventVersion);
        var detail = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            "日志错误激增：{0}s 内 {1} 条错误行", (int)_window.TotalSeconds, state.Hits.Count);
        await _events.PublishAsync(new ServiceAlerted
        {
            Flag = flag,
            AlertKey = "logSurge",
            Severity = HealthStatus.Degraded,
            Detail = detail,
            Version = version,
        }, CancellationToken.None).ConfigureAwait(false);
        await _audit.RecordAsync(new AuditEvent
        {
            Category = AuditCategory.Watchdog,
            Action = "LogSurge",
            Module = flag.Name,
            Detail = detail,
        }, CancellationToken.None).ConfigureAwait(false);
        _logger.Warning("日志激增告警 {Flag}：{Count} 条 / {Seconds}s", flag.Name, state.Hits.Count, (int)_window.TotalSeconds);
    }

    // 滞回解除：降到半数以下 → 审计恢复 + 重新武装（下轮再激增可再告警）。
    private async Task RearmAsync(ModuleFlag flag, WatchState state)
    {
        state.Alerted = false;
        await _audit.RecordAsync(new AuditEvent
        {
            Category = AuditCategory.Watchdog,
            Action = "LogSurgeRecovered",
            Module = flag.Name,
            Detail = "error rate below rearm threshold",
        }, CancellationToken.None).ConfigureAwait(false);
        _logger.Information("日志激增恢复 {Flag}", flag.Name);
    }
}
