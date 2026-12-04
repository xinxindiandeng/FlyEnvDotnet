using System.Collections.Concurrent;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Monitoring;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using Serilog;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 日志激增监控测试（P4 结转 #6 / P5 步骤 0）。
/// 覆盖：状态事件建/摘 tail 计划、无日志约定不监控、激增边沿告警 + 审计、
/// 持续错误不重复告警（防风暴）、滞回解除后可再告警、停止摘除后不再告警。
/// 真实 EventBus + 真实临时日志文件（P12 无 mock 框架）。
/// </summary>
public sealed class LogSurgeMonitorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "logsurge-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;
    private readonly BackgroundTaskRegistry _registry = new();
    private readonly InMemoryAuditSink _audit = new();
    private readonly ConcurrentQueue<ServiceAlerted> _alerts = new();
    private IEventBus _bus = null!;
    private LogSurgeMonitor _monitor = null!;

    /// <summary>建临时目录与日志文件。</summary>
    public LogSurgeMonitorTests()
    {
        Directory.CreateDirectory(_dir);
        _file = Path.Combine(_dir, "service.log");
        File.WriteAllText(_file, "startup ok" + System.Environment.NewLine);
    }

    /// <summary>清理临时目录与订阅。</summary>
    public void Dispose()
    {
        _monitor?.Dispose();
        _registry.CancelAllAsync().GetAwaiter().GetResult();
        // 守卫并发：监控/日志后台任务仍可能占用 _dir，吞掉良性 teardown 竞争异常。
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is DirectoryNotFoundException or IOException) { /* 残留临时目录可接受 */ }
    }

    // 构造监控（真实总线；resolver 指向临时日志文件）。
    private void NewMonitor(TimeSpan? window = null, int threshold = 3)
    {
        var logger = new LoggerConfiguration().CreateLogger();
        _bus = new EventBus(logger, _registry);
        _bus.Subscribe<ServiceAlerted>((e, _) => { _alerts.Enqueue(e); return Task.CompletedTask; });
        _monitor = new LogSurgeMonitor(_bus, _audit, logger, _ => _file, window, threshold);
    }

    // 发布状态事件（模拟 A3 启停广播）。
    private Task PublishAsync(ModuleFlag flag, ServiceRunState state)
        => _bus.PublishAsync(new ServiceStatusChanged { Flag = flag, State = state }, CancellationToken.None);

    // 追加错误行（触发 tail 增量匹配）。
    private void AppendErrors(int count)
    {
        var lines = string.Concat(Enumerable.Repeat(
            "[" + DateTimeOffset.UtcNow.ToString("HH:mm:ss") + "] ERROR something broke" + System.Environment.NewLine, count));
        File.AppendAllText(_file, lines);
    }

    // 发布状态事件并等待计划数达成（EventBus 订阅循环异步消费，广播可滞后于发布返回）。
    private async Task PublishAndWaitAsync(ModuleFlag flag, ServiceRunState state, int expectedWatches)
    {
        await PublishAsync(flag, state);
        var deadline = System.Environment.TickCount64 + 2000;
        while (_monitor.WatchCount != expectedWatches && System.Environment.TickCount64 < deadline)
            await Task.Delay(20);
    }

    [Fact]
    public async Task Running_Should_Create_Watch_And_Stopped_Should_Remove()
    {
        NewMonitor();
        var nginx = new ModuleFlag("nginx");

        await PublishAndWaitAsync(nginx, ServiceRunState.Running, 1);
        _monitor.WatchCount.Should().Be(1);

        await PublishAndWaitAsync(nginx, ServiceRunState.Stopped, 0);
        _monitor.WatchCount.Should().Be(0);
    }

    [Fact]
    public async Task NoLogFileConvention_Should_Not_Watch()
    {
        var logger = new LoggerConfiguration().CreateLogger();
        var bus = new EventBus(logger, _registry);
        var monitor = new LogSurgeMonitor(bus, _audit, logger, _ => null);
        try
        {
            await bus.PublishAsync(new ServiceStatusChanged { Flag = new ModuleFlag("mysql"), State = ServiceRunState.Running },
                CancellationToken.None);
            monitor.WatchCount.Should().Be(0); // 无日志约定：不监控（不是错误）
        }
        finally { monitor.Dispose(); }
    }

    // 等待 logSurge 告警达数（告警经 EventBus 异步消费，入队可滞后于 Tick 返回）。
    private async Task<int> AwaitSurgeAlertsAsync(int expected, int timeoutMs = 2000)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (System.Environment.TickCount64 < deadline && _alerts.Count(a => a.AlertKey == "logSurge") < expected)
            await Task.Delay(20);
        return _alerts.Count(a => a.AlertKey == "logSurge");
    }

    [Fact]
    public async Task Surge_Should_Alert_Once_With_Audit_EdgeTrigger()
    {
        NewMonitor(threshold: 3);
        var nginx = new ModuleFlag("nginx");
        await PublishAndWaitAsync(nginx, ServiceRunState.Running, 1);
        await _monitor.TickAsync(CancellationToken.None); // 首见：跳过既有内容

        AppendErrors(3);
        await _monitor.TickAsync(CancellationToken.None);

        (await AwaitSurgeAlertsAsync(1)).Should().Be(1);
        _alerts.Single(a => a.AlertKey == "logSurge").Severity.Should().Be(HealthStatus.Degraded);
        _audit.Events.Should().ContainSingle(e => e.Action == "LogSurge" && e.Module == "nginx");

        // 持续错误：边沿闭合，不重复告警（防风暴）。
        AppendErrors(5);
        await _monitor.TickAsync(CancellationToken.None);
        (await AwaitSurgeAlertsAsync(1)).Should().Be(1);
    }

    [Fact]
    public async Task BelowRearm_Should_Rearm_And_NextSurge_AlertsAgain()
    {
        NewMonitor(window: TimeSpan.FromMilliseconds(300), threshold: 3);
        var nginx = new ModuleFlag("nginx");
        await PublishAndWaitAsync(nginx, ServiceRunState.Running, 1);
        await _monitor.TickAsync(CancellationToken.None);

        AppendErrors(3);
        await _monitor.TickAsync(CancellationToken.None);
        (await AwaitSurgeAlertsAsync(1)).Should().Be(1);

        // 窗口滑出（时间戳过期）→ 低于滞回线 → 重新武装（审计恢复）。
        await Task.Delay(400);
        await _monitor.TickAsync(CancellationToken.None);
        _audit.Events.Should().Contain(e => e.Action == "LogSurgeRecovered");

        // 再次激增 → 第二条告警。
        AppendErrors(3);
        await _monitor.TickAsync(CancellationToken.None);
        (await AwaitSurgeAlertsAsync(2)).Should().Be(2);
    }

    [Fact]
    public async Task Stopped_Should_StopMonitoring()
    {
        NewMonitor(threshold: 3);
        var nginx = new ModuleFlag("nginx");
        await PublishAndWaitAsync(nginx, ServiceRunState.Running, 1);
        await _monitor.TickAsync(CancellationToken.None);

        await PublishAndWaitAsync(nginx, ServiceRunState.Stopped, 0);
        AppendErrors(10);
        await _monitor.TickAsync(CancellationToken.None);

        _alerts.Should().BeEmpty(); // 已摘除：错误行不再产生告警
    }

    /// <summary>内存审计 sink（断言激增/恢复留痕用）。</summary>
    private sealed class InMemoryAuditSink : IAuditSink
    {
        public ConcurrentQueue<AuditEvent> Events { get; } = new();

        public Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
        {
            Events.Enqueue(auditEvent);
            return Task.CompletedTask;
        }
    }
}
