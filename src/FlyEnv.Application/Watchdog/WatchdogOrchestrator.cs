using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Monitoring;
using FlyEnv.Infrastructure.Network;
using Serilog;

namespace FlyEnv.Application.Watchdog;

/// <summary>
/// 看门狗编排器（开发文档 A12 / P4 步骤 3 策略矩阵）。
/// 订阅告警事件按矩阵分发：崩溃→退避重启、僵死→默认仅告警（可配优雅停+强杀树+重启）、
/// 端口被抢→不重启+占用者识别（可配 PortKill）、内存超限→告警（可配重启）、
/// 数据损坏→禁自动重启、磁盘不足→预检拦截。放弃重启→failed 告警+审计+标记崩溃终态。
/// 所有处置动作必走 A3 仲裁（ILifecycleCoordinator，service:{flag} 单飞，验收 7 竞态防护）。
/// 边界：不做探活（A7）、不做日志激增检测的输入侧（LogTailWatcher 接线随 M1）。
/// 重启排程 / 内存扫描见 <c>WatchdogOrchestrator.Restart.cs</c>。
/// </summary>
public sealed partial class WatchdogOrchestrator : IDisposable
{
    /// <summary>每模块处置记账：窗口内重启时间戳队列 + 待执行重启 + 内存告警边沿。</summary>
    private sealed class FlagState
    {
        /// <summary>窗口内已执行的重启时间戳（预算剪枝用）。</summary>
        public readonly Queue<DateTimeOffset> Restarts = new();
        /// <summary>待执行重启的到期时间（null=无待执行；退避排程）。</summary>
        public DateTimeOffset? PendingRestartAt;
        /// <summary>待重启版本（执行时登记可能已移除，先存快照）。</summary>
        public string PendingVersion = string.Empty;
        /// <summary>内存超限告警边沿基线（防重复告警）。</summary>
        public bool MemoryAlerted;
    }

    /// <summary>磁盘预检阈值：安装根剩余空间低于此值拦截重启（ponytail: 常量先行，可配随 A12 配置面）。</summary>
    public const long MinFreeDiskBytes = 512L * 1024 * 1024;

    private readonly ConcurrentDictionary<ModuleFlag, FlagState> _states = new();
    // 数据损坏嫌疑（会话级禁自动重启；升级路径：人工确认后清除）。
    private readonly ConcurrentDictionary<ModuleFlag, bool> _noAutoRestart = new();
    private readonly IEventBus _events;
    private readonly IAuditSink _audit;
    private readonly ILifecycleCoordinator _lifecycle;
    private readonly RingBufferMetricsStore _ring;
    private readonly ILogger _logger;
    private readonly Func<ModuleFlag, WatchdogPolicy> _policy;
    private readonly Func<string, long>? _freeDiskBytes;
    private readonly IDisposable _alertSub;
    private readonly IDisposable _statusSub;
    private long _eventVersion;
    private int _ticking;

    /// <summary>
    /// 构造看门狗（订阅告警分发 + 状态竞态防护）。
    /// </summary>
    /// <param name="events">事件总线（告警入 / 处置告警出）。</param>
    /// <param name="audit">审计（六类特权操作必记，A9）。</param>
    /// <param name="lifecycle">A3 仲裁入口（处置动作唯一通道）。</param>
    /// <param name="ring">指标环形缓冲（内存阈值检测数据面）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="policy">策略解析器（默认全模块 DefaultPolicy；组合根可按模块分类覆盖）。</param>
    /// <param name="freeDiskBytes">磁盘剩余空间获取（测试注入口；null=DriveInfo）。</param>
    public WatchdogOrchestrator(
        IEventBus events, IAuditSink audit, ILifecycleCoordinator lifecycle,
        RingBufferMetricsStore ring, ILogger logger,
        Func<ModuleFlag, WatchdogPolicy>? policy = null,
        Func<string, long>? freeDiskBytes = null)
    {
        _events = events;
        _audit = audit;
        _lifecycle = lifecycle;
        _ring = ring;
        _logger = logger;
        _policy = policy ?? (_ => new WatchdogPolicy());
        _freeDiskBytes = freeDiskBytes;

        // 告警 → 矩阵分发（A7 health/portHeld/上游各告警键）。
        _alertSub = events.Subscribe<ServiceAlerted>((e, _) => OnAlertAsync(e));
        // 状态竞态防护：手动停止 → 取消待执行重启（防「自动重启撞上手动停止」，验收 7）。
        _statusSub = events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            if (e.State == ServiceRunState.Stopped && _states.TryGetValue(e.Flag, out var st))
                lock (st) { st.PendingRestartAt = null; }
            return Task.CompletedTask;
        });
    }

    /// <summary>常驻调度循环（PeriodicTimer 1s：到期重启执行 + 内存阈值扫描）；组合根经 registry 拉起。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            await TickAsync(ct).ConfigureAwait(false);
    }

    /// <summary>取消事件订阅（关停；与 <see cref="Monitoring.LogSurgeMonitor"/> 同约定）。</summary>
    public void Dispose()
    {
        _alertSub.Dispose();
        _statusSub.Dispose();
    }

    /// <summary>单轮调度：执行到期重启 → 内存阈值扫描。防重入（与 A7 TickAsync 同款约定）。</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _ticking, 1, 0) != 0)
            return;
        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var (flag, st) in _states)
            {
                DateTimeOffset? due;
                lock (st) { due = st.PendingRestartAt; }
                if (due is not null && now >= due.Value)
                    await ExecuteRestartAsync(flag, st, ct).ConfigureAwait(false);
            }
            await ScanMemoryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    // ---- 告警矩阵分发 ----

    // 告警入口：按 AlertKey 走处置分支；未知键（log.errorSurge 等）上游已告警，无需处置。
    private async Task OnAlertAsync(ServiceAlerted e)
    {
        var policy = _policy(e.Flag);
        if (!policy.Enabled)
            return;

        switch (e.AlertKey)
        {
            case "health.unhealthy":
                await OnUnhealthyAsync(e.Flag, policy).ConfigureAwait(false);
                break;
            case "portHeld":
                await OnPortHeldAsync(e.Flag, policy).ConfigureAwait(false);
                break;
            case "data.corruption":
                // 禁自动重启（会话级）+ 审计；不回发同名告警（防事件环）。
                _noAutoRestart[e.Flag] = true;
                await AuditAsync(e.Flag, "WatchdogCorruption", "data corruption suspected; auto-restart disabled").ConfigureAwait(false);
                _logger.Warning("数据损坏迹象 {Flag}：禁自动重启", e.Flag.Name);
                break;
        }
    }

    // 不健康分发：进程死=崩溃路径（退避重启）；进程活=僵死路径（默认仅告警，可配重启）。
    private async Task OnUnhealthyAsync(ModuleFlag flag, WatchdogPolicy policy)
    {
        if (_noAutoRestart.ContainsKey(flag))
            return; // 数据损坏嫌疑：禁自动重启。
        var entry = _lifecycle.GetRuntimeState(flag);
        if (entry is null)
            return; // 已手动停止：不复活（防自动重启撞上手动停止）。

        // 暂停中的服务探活必然失败（进程不在调度里，收不到请求也不会应答），
        // 但那是**用户意图**，不是僵死。少了这一条，看门狗会把「我主动暂停一下」
        // 当成故障并自动重启——暂停按钮形同虚设，用户还会以为是自己点错了。
        if (entry.State == ServiceRunState.Paused)
            return;

        if (IsProcessAlive(entry.Pid))
        {
            if (!policy.AutoRestartOnHang)
            {
                await AlertAsync(flag, "watchdog.hang", HealthStatus.Critical, "僵死（进程活但探活失败），默认仅告警").ConfigureAwait(false);
                return;
            }
            // 僵死重启：Stop 即「优雅停→超时强杀树」（A3 StopCoreAsync 链）→ Start。
        }
        else if (!policy.AutoRestart)
        {
            await AlertAsync(flag, "watchdog.crashNoRestart", HealthStatus.Critical, "进程退出，策略禁自动重启").ConfigureAwait(false);
            return;
        }

        await ScheduleRestartAsync(flag, entry.Version, policy).ConfigureAwait(false);
    }

    // 端口被抢（验收 4）：不重启；占用者识别进告警明细；策略显式开启才 PortKill（+审计）。
    private async Task OnPortHeldAsync(ModuleFlag flag, WatchdogPolicy policy)
    {
        var entry = _lifecycle.GetRuntimeState(flag);
        if (entry is null || entry.Ports.Count == 0)
        {
            // 启动对账期告警（登记已清）：无端口信息，仅记录（重启无论如何不做）。
            _logger.Warning("端口被抢 {Flag}：无运行态登记，跳过占用者识别", flag.Name);
            return;
        }

        foreach (var port in entry.Ports)
        {
            var pid = await PortOccupier.FindPidAsync(port, CancellationToken.None).ConfigureAwait(false);
            if (pid is null)
                continue; // 端口空闲或平台命令不可用：降级跳过。

            if (policy.KillPortOccupier)
            {
                PortOccupier.Kill(pid.Value);
                await AuditAsync(flag, "PortKill",
                    string.Format(CultureInfo.CurrentCulture, "port={0} pid={1}", port, pid)).ConfigureAwait(false);
                _logger.Warning("PortKill {Flag}：port={Port} pid={Pid}", flag.Name, port, pid);
            }
            await AlertAsync(flag, "port.occupied", HealthStatus.Critical,
                string.Format(CultureInfo.CurrentCulture, "port={0},occupierPid={1}", port, pid)).ConfigureAwait(false);
        }
    }

    // ---- 小工具 ----

    // 发布处置告警（Version 单调递增供消费方去重）。
    private async Task AlertAsync(ModuleFlag flag, string key, HealthStatus severity, string detail)
    {
        var version = (ulong)Interlocked.Increment(ref _eventVersion);
        await _events.PublishAsync(new ServiceAlerted
        {
            Flag = flag, AlertKey = key, Severity = severity, Detail = detail, Version = version,
        }, CancellationToken.None).ConfigureAwait(false);
    }

    // 看门狗动作审计（A9 六类之 Watchdog；Module 供审计查询页按模块过滤）。
    private Task AuditAsync(ModuleFlag flag, string action, string detail)
        => _audit.RecordAsync(new AuditEvent
        {
            Category = AuditCategory.Watchdog, Action = action, Module = flag.Name, Detail = detail,
        }, CancellationToken.None);
}
