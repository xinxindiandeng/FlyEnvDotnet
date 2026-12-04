using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;

namespace FlyEnv.Core.Monitoring;

/// <summary>
/// L3 协议探活委托（开发文档 M1.3 / A7）。
/// 入参为运行态声明的监听端口（可能为空——探活方回退默认端口），实现方完成一次协议级往返。
/// 放置 Core（而非 Application）：Infrastructure 模块探活目录需引用类型且不可反向依赖 Application。
/// </summary>
/// <param name="ports">运行态声明端口（空=用模块默认端口）。</param>
/// <param name="ct">取消令牌。</param>
/// <returns>单次探活结果。</returns>
public delegate Task<ProbeResult> ServiceProtocolProbe(IReadOnlyList<int> ports, CancellationToken ct);

/// <summary>
/// 健康状态（开发文档 C4 / A7 监控编排）。
/// </summary>
public enum HealthStatus
{
    /// <summary>未知（尚未探活）。</summary>
    Unknown,

    /// <summary>健康。</summary>
    Healthy,

    /// <summary> degraded（可服务但异常）。</summary>
    Degraded,

    /// <summary>不健康。</summary>
    Unhealthy,

    /// <summary>严重（须告警/止损）。</summary>
    Critical,
}

/// <summary>
/// 失败种类（开发文档 C4 / A12 看门狗决策）。
/// </summary>
public enum FailureKind
{
    /// <summary>进程退出。</summary>
    ProcessExit,

    /// <summary>探活超时。</summary>
    ProbeTimeout,

    /// <summary>资源耗尽。</summary>
    ResourceExhausted,

    /// <summary>内存溢出（OOM）。</summary>
    Oom,

    /// <summary>崩溃（非零退出/异常）。</summary>
    Crash,
}

/// <summary>
/// 单次探活结果（开发文档 C4）。
/// </summary>
public sealed record ProbeResult
{
    /// <summary>探活名称（如 http/tcp/process）。</summary>
    public string ProbeName { get; init; } = string.Empty;

    /// <summary>本次探活状态。</summary>
    public HealthStatus Status { get; init; }

    /// <summary>探活延迟。</summary>
    public TimeSpan Latency { get; init; }

    /// <summary>详情（禁敏感信息）。</summary>
    public string? Detail { get; init; }

    /// <summary>探活时间（UTC）。</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 服务健康聚合（开发文档 C4 / A7 AggregateHealthAsync）。
/// 三层探活（进程/端口/语义）合并判定后的整体健康。
/// </summary>
public sealed record ServiceHealth
{
    /// <summary>模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>整体健康状态。</summary>
    public HealthStatus Status { get; init; }

    /// <summary>各探活明细。</summary>
    public IReadOnlyList<ProbeResult> Probes { get; init; } = Array.Empty<ProbeResult>();

    /// <summary>聚合时间（UTC）。</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 看门狗策略（开发文档 C4 / A12 / P4 §2 策略矩阵）。
/// 控制连续失败阈值、重启退避、窗口内最大重启次数与各失败场景的处置开关。
/// 默认值面向安全：数据库类（进程活但探活死=僵死）默认仅告警不重启，防二次损坏（常见坑 §6）。
/// </summary>
public sealed record WatchdogPolicy
{
    /// <summary>是否启用看门狗（false=只告警不处置）。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>判定失败前的连续失败次数（默认 3，A7 聚合参考）。</summary>
    public int MaxConsecutiveFailures { get; init; } = 3;

    /// <summary>重启退避（指数退避基准：第 n 次重启延迟 = 基准×2^(n-1)，默认 5s）。</summary>
    public TimeSpan RestartBackoff { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>重启计数窗口（窗口内超过 MaxRestarts 次则放弃，默认 10min）。</summary>
    public TimeSpan RestartWindow { get; init; } = TimeSpan.FromSeconds(600);

    /// <summary>窗口内最大重启次数（超过 → 放弃 + failed 告警 + 审计，默认 3）。</summary>
    public int MaxRestarts { get; init; } = 3;

    /// <summary>崩溃（进程退出）是否自动重启（默认 true）。</summary>
    public bool AutoRestart { get; init; } = true;

    /// <summary>僵死（进程活但探活连续失败）是否自动重启（默认 false=仅告警；Nginx 类可显式开启）。</summary>
    public bool AutoRestartOnHang { get; init; }

    /// <summary>内存上限 MB（0=不检测；超限 → 告警）。</summary>
    public int MemoryLimitMB { get; init; }

    /// <summary>内存超限是否重启（默认 false=仅告警）。</summary>
    public bool RestartOnMemoryLimit { get; init; }

    /// <summary>端口被抢时是否 PortKill 占用进程（默认 false=仅识别+告警，误杀风险由用户承担）。</summary>
    public bool KillPortOccupier { get; init; }

    /// <summary>放弃重启等严重告警是否通知（发布 watchdog.gaveUp 事件，UI/通知渠道消费）。</summary>
    public bool Notify { get; init; } = true;
}

/// <summary>
/// 看门狗动作（开发文档 C4 / A12 DecideAsync）。
/// </summary>
public enum WatchdogAction
{
    /// <summary>无动作（继续观察）。</summary>
    None,

    /// <summary>重启。</summary>
    Restart,

    /// <summary>停止。</summary>
    Stop,

    /// <summary>告警。</summary>
    Alert,
}

/// <summary>
/// 看门狗决策（开发文档 C4 / A12）。
/// </summary>
public sealed record WatchdogDecision
{
    /// <summary>决定采取的动作。</summary>
    public WatchdogAction Action { get; init; }

    /// <summary>决策理由（审计/日志）。</summary>
    public string Reason { get; init; } = string.Empty;
}

/// <summary>
/// 告警事件（开发文档 C4 / A9 审计）。
/// </summary>
public sealed record AlertEvent
{
    /// <summary>关联模块。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>告警键（如 "health.critical"）。</summary>
    public string AlertKey { get; init; } = string.Empty;

    /// <summary>严重级别。</summary>
    public HealthStatus Severity { get; init; }

    /// <summary>消息（禁敏感信息）。</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>告警时间（UTC）。</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 服务资源指标采样（开发文档 C4 / I6 采集）。
/// 树聚合后的单一服务资源视图（A7 聚合、A12 内存阈值判断共用）。
/// </summary>
public sealed record ServiceMetrics
{
    /// <summary>常驻内存（字节，树求和）。</summary>
    public long RssBytes { get; init; }

    /// <summary>CPU 占用率（0–100×核数；首采无差分基线时为 0）。</summary>
    public double CpuPercent { get; init; }

    /// <summary>句柄数（树求和）。</summary>
    public long Handles { get; init; }

    /// <summary>采样时间（UTC）。</summary>
    public DateTimeOffset SampledAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 指标环形缓冲条目（开发文档 I6 / A7 MetricsRing）。
/// 按模块记录，供内存曲线回看（Slice lookback）。
/// </summary>
public sealed record MetricsSample
{
    /// <summary>模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>指标采样。</summary>
    public ServiceMetrics Metrics { get; init; } = new();

    /// <summary>入环时间（UTC）。</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}
