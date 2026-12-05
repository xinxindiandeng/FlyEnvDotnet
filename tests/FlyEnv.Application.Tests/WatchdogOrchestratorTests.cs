using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Watchdog;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Monitoring;
using Serilog;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 看门狗编排器测试（A12 / P4 步骤 3）。
/// 覆盖验收 2（崩溃退避重启/超预算放弃）、3（僵死分类处置）、4（端口被抢不重启+占用者识别）、
/// 5（内存超限告警）、7（手动停止竞态）+ 磁盘预检拦截 / 数据损坏禁自动重启 / 退避窗口滑动。
/// 真实依赖（真实 EventBus + 真实死/活进程 + 真实 TCP 监听），手写 stub 生命周期（P12 无 mock 框架）。
/// </summary>
public class WatchdogOrchestratorTests
{
    /// <summary>内存审计 sink（断言看门狗动作审计用）。</summary>
    private sealed class InMemoryAuditSink : IAuditSink
    {
        public ConcurrentQueue<AuditEvent> Events { get; } = new();

        public Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
        {
            Events.Enqueue(auditEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>生命周期 stub：记录启停/标记调用；Runtime 由测试驱动（崩溃→再登记死 PID）。</summary>
    private sealed class StubLifecycle : ILifecycleCoordinator
    {
        public ServiceRuntimeEntry? Runtime { get; set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int MarkCrashedCalls { get; private set; }
        public List<OperationSource> StartSources { get; } = new();
        public List<string> StartVersions { get; } = new();
        /// <summary>StartAsync 登记的 PID（默认活进程语义由测试赋值）。</summary>
        public int NextPid = 12345;

        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
        {
            StartCalls++;
            StartSources.Add(source);
            StartVersions.Add(version);
            Runtime = new ServiceRuntimeEntry
            {
                Flag = flag, Version = version, Pid = NextPid, State = ServiceRunState.Running,
            };
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        {
            StopCalls++;
            Runtime = null;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct)
        {
            MarkCrashedCalls++;
            Runtime = null;
            return Task.CompletedTask;
        }

        // 以下与看门狗路径无关：最小实现。
        public Task<OperationResult> RestartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct) => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> SwitchVersionAsync(ModuleFlag flag, string newVersion, OperationSource source, CancellationToken ct) => Task.FromResult(OperationResult.Ok());
        /// <inheritdoc />
        public Task<OperationResult> PauseAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());

        /// <inheritdoc />
        public Task<OperationResult> ResumeAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());

        public bool IsBusy(ModuleFlag flag) => false;
        public IReadOnlyList<OperationSnapshot> ActiveOperations() => Array.Empty<OperationSnapshot>();
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => Runtime;
        public IReadOnlyList<ServiceRuntimeEntry> RunningServices()
            => Runtime is null ? Array.Empty<ServiceRuntimeEntry>() : new[] { Runtime };
        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct) => Task.FromResult(new RuntimeReconcileResult());
    }

    /// <summary>测试夹具：真实 EventBus（告警收集/发布）+ stub 生命周期 + 真实环形缓冲。</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        public StubLifecycle Lifecycle { get; } = new();
        public InMemoryAuditSink Audit { get; } = new();
        public ConcurrentQueue<ServiceAlerted> Alerts { get; } = new();
        public RingBufferMetricsStore Ring { get; } = new();
        private readonly BackgroundTaskRegistry _registry = new();

        public IEventBus Bus { get; }
        public WatchdogOrchestrator Watchdog { get; }

        public Fixture(Func<ModuleFlag, WatchdogPolicy>? policy = null, Func<string, long>? freeDisk = null)
        {
            var logger = new LoggerConfiguration().CreateLogger();
            Bus = new EventBus(logger, _registry);
            Bus.Subscribe<ServiceAlerted>((e, _) => { Alerts.Enqueue(e); return Task.CompletedTask; });
            Watchdog = new WatchdogOrchestrator(Bus, Audit, Lifecycle, Ring, logger, policy, freeDisk);
        }

        /// <summary>发布告警（模拟 A7/对账上游）。</summary>
        public Task AlertAsync(ModuleFlag flag, string key)
            => Bus.PublishAsync(new ServiceAlerted { Flag = flag, AlertKey = key }, CancellationToken.None);

        public async ValueTask DisposeAsync() => await _registry.CancelAllAsync();
    }

    // 起跨平台长驻进程（ping/sleep），杀掉后作为「已崩溃 PID」。
    private static Process StartWorker()
        => Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 60 127.0.0.1") { UseShellExecute = false }
            : new ProcessStartInfo("sleep", "60") { UseShellExecute = false })
           ?? throw new InvalidOperationException("测试进程启动失败");

    /// <summary>启动并杀死一个进程，返回确定已死的 PID（崩溃路径输入）。</summary>
    private static async Task<int> DeadPidAsync()
    {
        var proc = StartWorker();
        proc.Kill(entireProcessTree: true);
        await Task.Delay(200); // 等 OS 收尸，防 GetProcessById 仍可见。
        return proc.Id;
    }

    // 登记「已崩溃」运行态（进程死但登记未清 = 看门狗视角的崩溃现场）。
    private static ServiceRuntimeEntry CrashedEntry(ModuleFlag flag, int pid, IReadOnlyList<int>? ports = null)
        => new()
        {
            Flag = flag, Version = "1.26.2", Pid = pid, State = ServiceRunState.Running,
            Ports = ports ?? Array.Empty<int>(),
        };

    // 等订阅循环消化完发布的事件（EventBus 异步分发，发布返回≠处理完成）；
    // 带条件时轮询至成立（2s 上限，全量并行负载容忍），否则固定让步 200ms。
    private static async Task DispatchAsync(Func<bool>? until = null)
    {
        if (until is null)
        {
            await Task.Delay(200);
            return;
        }
        var deadline = System.Environment.TickCount64 + 2000;
        while (System.Environment.TickCount64 < deadline)
        {
            if (until())
                return;
            await Task.Delay(50);
        }
    }

    [Fact(DisplayName = "崩溃（验收 2 前半）：unhealthy + 死 PID → 经 A3 重启（Watchdog 来源 + 审计）")]
    public async Task Crash_RestartsViaArbiter()
    {
        var dead = await DeadPidAsync();
        await using var fx = new Fixture(_ => new WatchdogPolicy { RestartBackoff = TimeSpan.Zero });
        var flag = new ModuleFlag("nginx");
        fx.Lifecycle.Runtime = CrashedEntry(flag, dead);

        await fx.AlertAsync(flag, "health.unhealthy");
        await DispatchAsync();
        await fx.Watchdog.TickAsync(CancellationToken.None);

        fx.Lifecycle.StartCalls.Should().Be(1);
        fx.Lifecycle.StopCalls.Should().Be(1); // 处置链 Stop（清死登记）→ Start。
        fx.Lifecycle.StartSources.Should().OnlyContain(s => s == OperationSource.Watchdog);
        fx.Audit.Events.Should().Contain(e => e.Action == "WatchdogRestart");
    }

    [Fact(DisplayName = "超预算放弃（验收 2 后半）：2 次重启后第 3 次 → 不重启 + gaveUp 告警 + 审计 + 标记崩溃")]
    public async Task Crash_ExceedsBudget_GivesUp()
    {
        var dead = await DeadPidAsync();
        await using var fx = new Fixture(_ => new WatchdogPolicy
        {
            MaxRestarts = 2, RestartBackoff = TimeSpan.Zero,
        });
        var flag = new ModuleFlag("mysql");

        // 三轮「崩溃 → 告警 → 调度」：前两轮重启，第三轮超预算放弃。
        for (var i = 0; i < 3; i++)
        {
            fx.Lifecycle.Runtime = CrashedEntry(flag, dead); // 每轮重新制造崩溃现场。
            await fx.AlertAsync(flag, "health.unhealthy");
            await DispatchAsync();
            await fx.Watchdog.TickAsync(CancellationToken.None);
        }

        fx.Lifecycle.StartCalls.Should().Be(2); // 仅前两次重启。
        fx.Lifecycle.MarkCrashedCalls.Should().Be(1); // 放弃 → 标记崩溃终态（failed 语义）。
        await DispatchAsync(() => fx.Alerts.Any(a => a.AlertKey == "watchdog.gaveUp"));
        fx.Alerts.Should().ContainSingle(a => a.AlertKey == "watchdog.gaveUp");
        fx.Audit.Events.Should().Contain(e => e.Action == "WatchdogGaveUp");
    }

    [Fact(DisplayName = "退避窗口滑动：超预算后窗口滑出 → 预算恢复可再重启")]
    public async Task Crash_WindowSlides_BudgetRecovers()
    {
        var dead = await DeadPidAsync();
        await using var fx = new Fixture(_ => new WatchdogPolicy
        {
            MaxRestarts = 1, RestartBackoff = TimeSpan.Zero, RestartWindow = TimeSpan.FromMilliseconds(300),
        });
        var flag = new ModuleFlag("nginx");

        fx.Lifecycle.Runtime = CrashedEntry(flag, dead);
        await fx.AlertAsync(flag, "health.unhealthy");
        await DispatchAsync();
        await fx.Watchdog.TickAsync(CancellationToken.None);
        fx.Lifecycle.StartCalls.Should().Be(1);

        await Task.Delay(400); // 窗口滑出：上次重启时间戳被剪枝。
        fx.Lifecycle.Runtime = CrashedEntry(flag, dead);
        await fx.AlertAsync(flag, "health.unhealthy");
        await DispatchAsync();
        await fx.Watchdog.TickAsync(CancellationToken.None);
        fx.Lifecycle.StartCalls.Should().Be(2); // 预算恢复。
        fx.Alerts.Should().NotContain(a => a.AlertKey == "watchdog.gaveUp");
    }

    [Fact(DisplayName = "僵死（验收 3）：进程活探活死 + 默认策略 → 仅告警不重启（数据库类安全默认）")]
    public async Task Hang_DefaultPolicy_AlertsOnly()
    {
        await using var fx = new Fixture(_ => new WatchdogPolicy { RestartBackoff = TimeSpan.Zero });
        var flag = new ModuleFlag("mysql");
        fx.Lifecycle.Runtime = CrashedEntry(flag, System.Environment.ProcessId); // 活 PID=僵死现场。

        await fx.AlertAsync(flag, "health.unhealthy");
        await DispatchAsync(() => fx.Alerts.Any(a => a.AlertKey == "watchdog.hang"));

        fx.Lifecycle.StartCalls.Should().Be(0);
        fx.Alerts.Should().ContainSingle(a => a.AlertKey == "watchdog.hang");
    }

    [Fact(DisplayName = "僵死（验收 3）：AutoRestartOnHang 显式开启（Nginx 类）→ 优雅停+强杀树+重启")]
    public async Task Hang_PolicyEnabled_Restarts()
    {
        await using var fx = new Fixture(_ => new WatchdogPolicy
        {
            AutoRestartOnHang = true, RestartBackoff = TimeSpan.Zero,
        });
        var flag = new ModuleFlag("nginx");
        fx.Lifecycle.Runtime = CrashedEntry(flag, System.Environment.ProcessId);

        await fx.AlertAsync(flag, "health.unhealthy");
        await DispatchAsync();
        await fx.Watchdog.TickAsync(CancellationToken.None);

        fx.Lifecycle.StopCalls.Should().Be(1); // Stop=优雅停→超时强杀树（A3 链）。
        fx.Lifecycle.StartCalls.Should().Be(1);
    }

    [Fact(DisplayName = "手动停止竞态（验收 7）：待重启排程后手动停止 → 排程取消不复活")]
    public async Task PendingRestart_ManualStop_Cancels()
    {
        var dead = await DeadPidAsync();
        await using var fx = new Fixture(_ => new WatchdogPolicy { RestartBackoff = TimeSpan.FromMilliseconds(250) });
        var flag = new ModuleFlag("nginx");
        fx.Lifecycle.Runtime = CrashedEntry(flag, dead);

        await fx.AlertAsync(flag, "health.unhealthy"); // 排程：250ms 退避后到期。
        await DispatchAsync();
        await fx.Watchdog.TickAsync(CancellationToken.None);
        fx.Lifecycle.StartCalls.Should().Be(0); // 退避未到：尚未重启。

        // 手动停止先到（状态事件）→ 看门狗让位，防「自动重启撞上手动停止」。
        await fx.Bus.PublishAsync(new ServiceStatusChanged { Flag = flag, State = ServiceRunState.Stopped }, CancellationToken.None);
        await DispatchAsync();
        fx.Lifecycle.Runtime = null;

        await Task.Delay(300); // 退避到期。
        await fx.Watchdog.TickAsync(CancellationToken.None);
        fx.Lifecycle.StartCalls.Should().Be(0);
    }

    [Fact(DisplayName = "端口被抢（验收 4）：不重启 + 占用者识别进告警明细（真实 netstat 探测本测试监听）")]
    public async Task PortHeld_NoRestart_IdentifiesOccupier()
    {
        await using var fx = new Fixture();
        var flag = new ModuleFlag("nginx");

        // 真实 TCP 监听（占用者=本测试进程），运行态声明该端口。
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            fx.Lifecycle.Runtime = CrashedEntry(flag, System.Environment.ProcessId, new[] { port });

            await fx.AlertAsync(flag, "portHeld");
            await DispatchAsync(() => fx.Alerts.Any(a => a.AlertKey == "port.occupied")); // 含 netstat 子进程探测。

            fx.Lifecycle.StartCalls.Should().Be(0); // 端口被抢：绝不重启。
            var alert = fx.Alerts.Should().ContainSingle(a => a.AlertKey == "port.occupied").Subject;
            alert.Detail.Should().Contain("port=" + port).And.Contain("occupierPid=");
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact(DisplayName = "数据损坏：corruption 告警 → 禁自动重启（后续崩溃不处置不告警）")]
    public async Task Corruption_BlocksAutoRestart()
    {
        var dead = await DeadPidAsync();
        await using var fx = new Fixture(_ => new WatchdogPolicy { RestartBackoff = TimeSpan.Zero });
        var flag = new ModuleFlag("mysql");

        await fx.AlertAsync(flag, "data.corruption");
        await DispatchAsync(() => fx.Audit.Events.Any(e => e.Action == "WatchdogCorruption"));
        fx.Audit.Events.Should().Contain(e => e.Action == "WatchdogCorruption");

        // 嫌疑期内崩溃：既不重启也不告警放弃（禁自动重启优先级最高）。
        fx.Lifecycle.Runtime = CrashedEntry(flag, dead);
        await fx.AlertAsync(flag, "health.unhealthy");
        await DispatchAsync();
        await fx.Watchdog.TickAsync(CancellationToken.None);

        fx.Lifecycle.StartCalls.Should().Be(0);
        fx.Alerts.Should().NotContain(a => a.AlertKey == "watchdog.gaveUp");
    }

    [Fact(DisplayName = "磁盘不足预检：剩余空间低于阈值 → 拦截重启 + 告警 + 审计")]
    public async Task Restart_InsufficientDisk_Blocked()
    {
        var dead = await DeadPidAsync();
        await using var fx = new Fixture(
            _ => new WatchdogPolicy { RestartBackoff = TimeSpan.Zero },
            _ => 0L) // 磁盘剩余 0 字节（注入口）。
        {
        };
        var flag = new ModuleFlag("nginx");
        fx.Lifecycle.Runtime = CrashedEntry(flag, dead);

        await fx.AlertAsync(flag, "health.unhealthy");
        await DispatchAsync();
        await fx.Watchdog.TickAsync(CancellationToken.None);

        fx.Lifecycle.StartCalls.Should().Be(0);
        await DispatchAsync(() => fx.Alerts.Any(a => a.AlertKey == "disk.insufficient"));
        fx.Alerts.Should().ContainSingle(a => a.AlertKey == "disk.insufficient");
        fx.Audit.Events.Should().Contain(e => e.Action == "WatchdogDiskBlocked");
    }

    [Fact(DisplayName = "内存超限（验收 5 告警部分）：RSS 超阈值 → 边沿告警一次；默认不重启")]
    public async Task MemoryOverLimit_AlertsOnce()
    {
        await using var fx = new Fixture(_ => new WatchdogPolicy { MemoryLimitMB = 10 });
        var flag = new ModuleFlag("nginx");
        fx.Lifecycle.Runtime = CrashedEntry(flag, System.Environment.ProcessId);

        // 环形缓冲灌入超限采样（200MB > 10MB；A7 采集入环的数据面）。
        fx.Ring.Append(new MetricsSample
        {
            Flag = flag,
            Metrics = new ServiceMetrics { RssBytes = 200L * 1024 * 1024 },
        });

        await fx.Watchdog.TickAsync(CancellationToken.None);
        await DispatchAsync(() => fx.Alerts.Any(a => a.AlertKey == "memory.limit"));
        await fx.Watchdog.TickAsync(CancellationToken.None); // 第二轮：边沿已过，不重复告警。

        fx.Alerts.Count(a => a.AlertKey == "memory.limit").Should().Be(1);
        fx.Lifecycle.StartCalls.Should().Be(0); // 默认仅告警。
    }
}
