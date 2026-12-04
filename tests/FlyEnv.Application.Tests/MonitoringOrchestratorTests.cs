using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Monitoring;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Monitoring;
using Serilog;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 监控编排器测试（A7 / P4 步骤 2）。
/// 覆盖：健康聚合 + 指标入环 / 连续失败降级（边沿告警一次）/ L2 恢复审计 /
/// L3 未注册降级链（验收 9）/ 计划摘除零开销。
/// 真实依赖（真实进程 + 真实 TCP 监听），无 mock 框架（P12）。
/// </summary>
public class MonitoringOrchestratorTests
{
    /// <summary>内存审计 sink（断言告警/恢复审计用）。</summary>
    private sealed class InMemoryAuditSink : IAuditSink
    {
        public ConcurrentQueue<AuditEvent> Events { get; } = new();

        public Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
        {
            Events.Enqueue(auditEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>运行态查表 stub（IRuntimeStateLookup 窄接口，3 行实现）。</summary>
    private sealed class StubStateLookup : IRuntimeStateLookup
    {
        public ServiceRuntimeEntry? Entry = null;
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => Entry;
    }

    /// <summary>测试夹具：真实 EventBus（告警收集）+ 内存审计 + 短间隔编排器。</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        public MonitoringOrchestrator Orchestrator { get; }
        public ConcurrentQueue<ServiceAlerted> Alerts { get; } = new();
        public InMemoryAuditSink Audit { get; } = new();
        public RingBufferMetricsStore Ring { get; } = new();
        private readonly BackgroundTaskRegistry _registry = new();

        public Fixture(int threshold = 2)
        {
            var bus = new EventBus(new LoggerConfiguration().CreateLogger(), _registry);
            bus.Subscribe<ServiceAlerted>((e, _) => { Alerts.Enqueue(e); return Task.CompletedTask; });
            // 间隔 0：每轮 Tick 全层必然到期（确定性驱动状态机，避免亚毫秒时钟竞态）。
            Orchestrator = new MonitoringOrchestrator(
                bus, Audit, new StubStateLookup(), new ProcTreeMetricsCollector(), Ring,
                new LoggerConfiguration().CreateLogger(),
                failureThreshold: threshold,
                l1Interval: TimeSpan.Zero,
                l2Interval: TimeSpan.Zero,
                l3Interval: TimeSpan.Zero);
        }

        public async ValueTask DisposeAsync() => await _registry.CancelAllAsync();
    }

    // 起跨平台长驻进程（ping/sleep）。
    private static Process StartWorker()
        => Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 60 127.0.0.1") { UseShellExecute = false }
            : new ProcessStartInfo("sleep", "60") { UseShellExecute = false })
           ?? throw new InvalidOperationException("测试进程启动失败");

    // 轮询等条件成立（事件总线异步分发，全量并行时订阅循环消费有延迟；超时由后续断言兜底报错）。
    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = System.Environment.TickCount64 + 3000;
        while (System.Environment.TickCount64 < deadline)
        {
            if (condition())
                return;
            await Task.Delay(50);
        }
    }

    [Fact(DisplayName = "健康路径：进程活+端口听 → Healthy + 指标入环")]
    public async Task Tick_HealthyService_AggregatesAndRecordsMetrics()
    {
        using var proc = StartWorker();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using var fx = new Fixture();

        try
        {
            var flag = new ModuleFlag("nginx");
            fx.Orchestrator.EnsurePlan(flag, proc.Id, new[] { port });
            await fx.Orchestrator.TickAsync(CancellationToken.None);

            var health = await fx.Orchestrator.AggregateHealthAsync(flag, CancellationToken.None);
            health.Status.Should().Be(HealthStatus.Healthy);
            health.Probes.Should().Contain(p => p.ProbeName == "process")
                .And.Contain(p => p.ProbeName == "tcp");

            // L1 采集即入环：内存曲线数据面有采样。
            fx.Ring.Slice(flag, TimeSpan.FromHours(1)).Should().NotBeEmpty();
        }
        finally
        {
            listener.Stop();
            proc.Kill(entireProcessTree: true);
        }
    }

    [Fact(DisplayName = "连续失败：轮1 Degraded 无告警 → 轮2 Unhealthy 告警一次 → 轮3 不重复")]
    public async Task Tick_ConsecutiveFailures_EdgeTriggeredAlert()
    {
        using var proc = StartWorker();
        proc.Kill(entireProcessTree: true); // 直接用死 PID 走失败路径。
        await Task.Delay(200);
        await using var fx = new Fixture(threshold: 2);

        var flag = new ModuleFlag("mysql");
        fx.Orchestrator.EnsurePlan(flag, proc.Id, Array.Empty<int>());

        // 轮 1：failures=1 → Degraded（观察中，不告警）。
        await fx.Orchestrator.TickAsync(CancellationToken.None);
        (await fx.Orchestrator.AggregateHealthAsync(flag, CancellationToken.None)).Status
            .Should().Be(HealthStatus.Degraded);
        fx.Alerts.Should().BeEmpty();

        // 轮 2：failures=2 → Unhealthy，边沿触发告警 + 审计（异步分发 → 轮询落地）。
        await fx.Orchestrator.TickAsync(CancellationToken.None);
        (await fx.Orchestrator.AggregateHealthAsync(flag, CancellationToken.None)).Status
            .Should().Be(HealthStatus.Unhealthy);
        await UntilAsync(() => fx.Alerts.Any(a => a.Flag.Equals(flag) && a.AlertKey == "health.unhealthy"));
        fx.Alerts.Should().ContainSingle(a => a.Flag.Equals(flag) && a.AlertKey == "health.unhealthy");
        fx.Audit.Events.Should().Contain(e => e.Action == "HealthAlert");

        // 轮 3：仍失败 → 状态无迁移，不重复告警（防告警风暴）。
        await fx.Orchestrator.TickAsync(CancellationToken.None);
        fx.Alerts.Count(a => a.Flag.Equals(flag)).Should().Be(1);
    }

    [Fact(DisplayName = "L2 恢复：端口关闭降级告警 → 重新监听 → Healthy + 恢复审计")]
    public async Task Tick_PortRecovers_RecordsRecoveryAudit()
    {
        using var proc = StartWorker();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop(); // 先关：走 L2 失败路径（进程活、端口死）。
        await using var fx = new Fixture(threshold: 2);

        var flag = new ModuleFlag("redis");
        fx.Orchestrator.EnsurePlan(flag, proc.Id, new[] { port });

        // 两轮失败 → Unhealthy 告警（异步分发 → 轮询落地）。
        await fx.Orchestrator.TickAsync(CancellationToken.None);
        await fx.Orchestrator.TickAsync(CancellationToken.None);
        await UntilAsync(() => fx.Alerts.Any(a => a.Flag.Equals(flag)));
        fx.Alerts.Should().ContainSingle(a => a.Flag.Equals(flag));

        // 端口恢复监听 → 下一轮 Healthy + HealthRecovered 审计（不广播恢复事件）。
        var revived = new TcpListener(IPAddress.Loopback, port);
        try
        {
            revived.Start();
            await fx.Orchestrator.TickAsync(CancellationToken.None);

            (await fx.Orchestrator.AggregateHealthAsync(flag, CancellationToken.None)).Status
                .Should().Be(HealthStatus.Healthy);
            fx.Audit.Events.Should().Contain(e => e.Action == "HealthRecovered");
        }
        finally
        {
            revived.Stop();
            proc.Kill(entireProcessTree: true);
        }
    }

    [Fact(DisplayName = "降级链（验收 9）：L3 未注册 → 仅 L1+L2；注册 → protocol 探活出现")]
    public async Task L3_Missing_DegradesToL1L2()
    {
        using var proc = StartWorker();
        await using var fx = new Fixture();
        var flag = new ModuleFlag("postgres");

        try
        {
            fx.Orchestrator.EnsurePlan(flag, proc.Id, Array.Empty<int>());

            // L3 未注册：探活明细只有 process（无 protocol）——自动降级 L1+L2。
            var before = await fx.Orchestrator.AggregateHealthAsync(flag, CancellationToken.None);
            before.Probes.Should().OnlyContain(p => p.ProbeName == "process");
            before.Status.Should().Be(HealthStatus.Healthy);

            // 注册 L3 → protocol 探活出现（模拟 MySQL ping；端口入参可忽略）。
            fx.Orchestrator.RegisterL3(flag, (_, _) => Task.FromResult(new ProbeResult
            {
                ProbeName = "protocol",
                Status = HealthStatus.Healthy,
            }));
            var after = await fx.Orchestrator.AggregateHealthAsync(flag, CancellationToken.None);
            after.Probes.Should().Contain(p => p.ProbeName == "protocol");
        }
        finally
        {
            proc.Kill(entireProcessTree: true);
        }
    }

    [Fact(DisplayName = "计划摘除：RemovePlan → 零计划零开销")]
    public async Task RemovePlan_DropsToZero()
    {
        await using var fx = new Fixture();
        var flag = new ModuleFlag("nginx");

        fx.Orchestrator.EnsurePlan(flag, 12345, new[] { 80 });
        fx.Orchestrator.PlanCount.Should().Be(1);

        fx.Orchestrator.RemovePlan(flag);
        fx.Orchestrator.PlanCount.Should().Be(0);
    }
}
