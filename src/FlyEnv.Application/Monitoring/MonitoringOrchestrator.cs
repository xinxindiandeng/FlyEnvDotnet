using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Monitoring;
using Serilog;

namespace FlyEnv.Application.Monitoring;

/// <summary>
/// 监控编排器（开发文档 A7 / P4 步骤 2）。
/// 仅对运行中服务建探活计划（未运行零开销）；L1 进程 / L2 端口 / L3 协议（M1 步骤 4 补）三层探活，
/// 聚合判定（连续 N 次失败才降级，防瞬时抖动误判）；Unhealthy 边沿触发告警 → A5 广播 + A9 审计。
/// L3 未注册 → 自动降级 L1+L2（验收清单 9 降级链）。
/// 采集超周期降频：到期才探 + 完成后才推下一轮（超时轮自然延后）；TickAsync 防重入。
/// 边界：不做处置（A12）、不持久化（环形缓冲在 I6）。
/// </summary>
public sealed class MonitoringOrchestrator : IDisposable
{
    /// <summary>探活计划（每运行服务一份）。</summary>
    private sealed class ProbePlan
    {
        /// <summary>根 PID（L1 记账 + 存活判定）。</summary>
        public int Pid;
        /// <summary>声明端口（L2 逐口探活）。</summary>
        public IReadOnlyList<int> Ports = Array.Empty<int>();
        /// <summary>L1 下次到期（UTC）。</summary>
        public DateTimeOffset NextL1At;
        /// <summary>L2 下次到期（UTC）。</summary>
        public DateTimeOffset NextL2At;
        /// <summary>L3 下次到期（UTC）。</summary>
        public DateTimeOffset NextL3At;
        /// <summary>连续失败次数（聚合降级阈值用）。</summary>
        public int ConsecutiveFailures;
        /// <summary>最近聚合状态（边沿触发告警的基线）。</summary>
        public HealthStatus LastStatus = HealthStatus.Unknown;
        /// <summary>最近一轮探活明细（AggregateHealthAsync 缓存返回）。</summary>
        public IReadOnlyList<ProbeResult> LastProbes = Array.Empty<ProbeResult>();
    }

    /// <summary>默认连续失败降级阈值（常见坑 §6：瞬时抖动 → 连续 N 次才判失败）。</summary>
    public const int DefaultFailureThreshold = 3;

    /// <summary>常驻探活轮询周期：Watchdog 1s 处理自愈、监控 5s 即足；超周期采集自然降频。</summary>
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<ModuleFlag, ProbePlan> _plans = new();
    private readonly ConcurrentDictionary<ModuleFlag, ServiceProtocolProbe> _l3Probes = new();
    private readonly IEventBus _events;
    private readonly IAuditSink _audit;
    private readonly IRuntimeStateLookup _lifecycle;
    private readonly ProcTreeMetricsCollector _collector;
    private readonly RingBufferMetricsStore _ring;
    private readonly ILogger _logger;
    private readonly int _failureThreshold;
    private readonly TimeSpan _l1Interval;
    private readonly TimeSpan _l2Interval;
    private readonly TimeSpan _l3Interval;
    private readonly IDisposable? _statusSubscription;
    private long _eventVersion;
    private int _ticking;

    /// <summary>构造编排器（订阅 ServiceStatusChanged 维护计划）。</summary>
    public MonitoringOrchestrator(
        IEventBus events, IAuditSink audit, IRuntimeStateLookup lifecycle,
        ProcTreeMetricsCollector collector, RingBufferMetricsStore ring,
        ILogger logger,
        int failureThreshold = DefaultFailureThreshold,
        TimeSpan? l1Interval = null, TimeSpan? l2Interval = null, TimeSpan? l3Interval = null)
    {
        _events = events;
        _audit = audit;
        _lifecycle = lifecycle;
        _collector = collector;
        _ring = ring;
        _logger = logger;
        _failureThreshold = Math.Max(1, failureThreshold);
        // 频率分级可配（开发文档 A7：L1 5s / L2 15s / L3 60s）。
        _l1Interval = l1Interval ?? TimeSpan.FromSeconds(5);
        _l2Interval = l2Interval ?? TimeSpan.FromSeconds(15);
        _l3Interval = l3Interval ?? TimeSpan.FromSeconds(60);

        // 事件驱动计划维护：Running/Adopted → 建计划；其余（Stopped/Crashed）→ 摘除（零开销）。
        _statusSubscription = events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            if (e.State is ServiceRunState.Running or ServiceRunState.Adopted)
            {
                var entry = _lifecycle.GetRuntimeState(e.Flag);
                if (entry is not null)
                    EnsurePlan(e.Flag, entry.Pid, entry.Ports);
            }
            else
            {
                RemovePlan(e.Flag);
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>取消状态事件订阅（关停；与 <see cref="LogSurgeMonitor"/> 同约定——
    /// 不取消的话 EventBus 的读循环会永远持有本实例）。</summary>
    public void Dispose() => _statusSubscription?.Dispose();

    /// <summary>注册/刷新探活计划（测试与手动登记入口；生产由状态事件驱动）。</summary>
    public void EnsurePlan(ModuleFlag flag, int pid, IReadOnlyList<int> ports)
    {
        var plan = _plans.GetOrAdd(flag, _ => new ProbePlan());
        plan.Pid = pid;
        plan.Ports = ports;
    }

    /// <summary>摘除计划（服务停止 → 零开销）。</summary>
    public void RemovePlan(ModuleFlag flag) => _plans.TryRemove(flag, out _);

    /// <summary>注册 L3 协议探活（M1.3 各模块探活目录；未注册自动降级 L1+L2）。
    /// 委托入参为运行态声明端口（空 → 探活方回退模块默认端口）。</summary>
    public void RegisterL3(ModuleFlag flag, ServiceProtocolProbe probe) => _l3Probes[flag] = probe;

    /// <summary>当前计划数（诊断/测试）。</summary>
    public int PlanCount => _plans.Count;

    /// <summary>
    /// 单轮调度：遍历计划执行到期探活 → 聚合 → 状态迁移（边沿告警/审计）→ 指标入环。
    /// 防重入：上一轮未完成则跳过（采集超周期自动降频的最小实现）。
    /// </summary>
    public async Task TickAsync(CancellationToken ct)
    {
        if (System.Threading.Interlocked.CompareExchange(ref _ticking, 1, 0) != 0)
            return;
        try
        {
            foreach (var (flag, plan) in _plans)
                await ProbePlanAsync(flag, plan, ct).ConfigureAwait(false);
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _ticking, 0);
        }
    }

    /// <summary>常驻调度循环（探活轮询周期；Watchdog 保持 1s 处理自愈，监控 5s 足矣）。
    /// 采集超周期自然降频 + TickAsync 防重入兜底；降为配置项前先命名常量。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(ProbeInterval);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            await TickAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 聚合健康查询（诊断中心数据面）：有缓存直接返回；无缓存现场探测一轮。
    /// </summary>
    public async Task<ServiceHealth> AggregateHealthAsync(ModuleFlag flag, CancellationToken ct)
    {
        if (_plans.TryGetValue(flag, out var plan) && plan.LastProbes.Count > 0)
            return new ServiceHealth { Flag = flag, Status = plan.LastStatus, Probes = plan.LastProbes };

        // 无计划/无缓存：现场探测一轮（不建计划，不动告警状态机）。
        var probes = await RunProbesAsync(flag, new ProbePlan(), probeL3: true, ct).ConfigureAwait(false);
        var status = Aggregate(probes);
        return new ServiceHealth { Flag = flag, Status = status, Probes = probes };
    }

    // 单计划探活 + 聚合 + 状态机迁移。
    private async Task ProbePlanAsync(ModuleFlag flag, ProbePlan plan, CancellationToken ct)
    {
        var probes = await RunProbesAsync(flag, plan, probeL3: true, ct).ConfigureAwait(false);
        if (probes.Count == 0)
            return; // 未到期的层全跳过：不动状态机。

        plan.LastProbes = probes;
        var failed = probes.Any(p => p.Status == HealthStatus.Unhealthy);
        plan.ConsecutiveFailures = failed ? plan.ConsecutiveFailures + 1 : 0;

        // 聚合判定：0 失败=Healthy；<N=Degraded（观察中）；≥N=Unhealthy（降级定级）。
        var status = plan.ConsecutiveFailures switch
        {
            0 => HealthStatus.Healthy,
            var n when n >= _failureThreshold => HealthStatus.Unhealthy,
            _ => HealthStatus.Degraded,
        };

        if (status == plan.LastStatus)
        {
            plan.LastStatus = status;
            return; // 无迁移：告警边沿触发，重复状态不重复告警。
        }

        var previous = plan.LastStatus;
        plan.LastStatus = status;
        await OnTransitionAsync(flag, previous, status, plan.ConsecutiveFailures).ConfigureAwait(false);
    }

    // 到期层探活：L1 进程（+指标入环）/ L2 端口 / L3 协议（注册才探）。
    private async Task<IReadOnlyList<ProbeResult>> RunProbesAsync(
        ModuleFlag flag, ProbePlan plan, bool probeL3, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var probes = new List<ProbeResult>();

        // L1：进程存活 + 资源记账（采集即入环，A7 聚合数据源）。
        if (now >= plan.NextL1At)
        {
            plan.NextL1At = now + _l1Interval; // 完成后推下一轮：超周期自然降频。
            var metrics = await _collector.CollectTreeAsync(plan.Pid, ct).ConfigureAwait(false);
            if (metrics is not null)
            {
                _ring.Append(new MetricsSample { Flag = flag, Metrics = metrics });
                probes.Add(new ProbeResult { ProbeName = "process", Status = HealthStatus.Healthy, Detail = "pid " + plan.Pid });
            }
            else
            {
                probes.Add(new ProbeResult { ProbeName = "process", Status = HealthStatus.Unhealthy, Detail = "pid " + plan.Pid + " not found" });
            }
        }

        // L2：声明端口逐口 TCP 探活。
        if (now >= plan.NextL2At)
        {
            plan.NextL2At = now + _l2Interval;
            foreach (var port in plan.Ports)
                probes.Add(await FlyEnv.Infrastructure.Network.PortProbe.ProbePortAsync(port, 1500, ct).ConfigureAwait(false));
        }

        // L3：协议探活（注册才探；未注册自动降级 L1+L2 —— 验收清单 9）。
        // 入参传声明端口：探活方按「含默认口→默认口，否则首口，空→默认口」选取（M1.3 目录）。
        if (probeL3 && now >= plan.NextL3At && _l3Probes.TryGetValue(flag, out var l3))
        {
            plan.NextL3At = now + _l3Interval;
            probes.Add(await l3(plan.Ports, ct).ConfigureAwait(false));
        }

        return probes;
    }

    // 状态迁移处理：进入 Unhealthy → 广播告警 + 审计；恢复 Healthy → 审计（不广播）。
    private async Task OnTransitionAsync(ModuleFlag flag, HealthStatus previous, HealthStatus status, int failures)
    {
        if (status == HealthStatus.Unhealthy)
        {
            var version = (ulong)System.Threading.Interlocked.Increment(ref _eventVersion);
            await _events.PublishAsync(new ServiceAlerted
            {
                Flag = flag,
                AlertKey = "health.unhealthy",
                Severity = HealthStatus.Critical,
                Version = version,
            }, CancellationToken.None).ConfigureAwait(false);

            await _audit.RecordAsync(new AuditEvent
            {
                Category = AuditCategory.Watchdog,
                Action = "HealthAlert",
                Module = flag.Name,
                Detail = string.Format(CultureInfo.CurrentCulture, "unhealthy after {0} consecutive failures (was {1})", failures, previous),
            }, CancellationToken.None).ConfigureAwait(false);
            _logger.Warning("健康降级告警 {Flag}：连续 {Failures} 次失败", flag.Name, failures);
        }
        else if (previous == HealthStatus.Unhealthy && status == HealthStatus.Healthy)
        {
            await _audit.RecordAsync(new AuditEvent
            {
                Category = AuditCategory.Watchdog,
                Action = "HealthRecovered",
                Module = flag.Name,
                Detail = "probes healthy again",
            }, CancellationToken.None).ConfigureAwait(false);
            _logger.Information("健康恢复 {Flag}", flag.Name);
        }
    }

    // 聚合：任一探活 Unhealthy 即视为失败轮。
    private static HealthStatus Aggregate(IReadOnlyList<ProbeResult> probes)
        => probes.Any(p => p.Status == HealthStatus.Unhealthy) ? HealthStatus.Unhealthy : HealthStatus.Healthy;
}
