using System.Collections.Concurrent;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Orchestration;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// ModuleHost 优雅排空与内存超限测试（P4 结转 #5 / P5 步骤 0）。
/// 覆盖：DrainAsync 三段式（摘除→通知→等退出→强杀兜底）、排空中心跳不回登记、
/// 超限 → 审计 + 排空 + 原参数重建（任务无损迁移）、未超限/无采集面不动作、冷却防风暴。
/// Stub 执行器（P12 无 mock 框架）+ 内存审计 sink。
/// </summary>
public sealed class ModuleHostDrainTests
{
    /// <summary>内存审计 sink（断言超限重启留痕）。</summary>
    private sealed class InMemoryAuditSink : IAuditSink
    {
        public ConcurrentQueue<AuditEvent> Events { get; } = new();

        public Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
        {
            Events.Enqueue(auditEvent);
            return Task.CompletedTask;
        }
    }

    // 构造编排器（短排空超时，测试确定性；holdDrain=true 时 drain 通知挂起以观察排空中状态）。
    // 返回 (编排器, drain 门闩)：门闩默认完成，仅「排空中」用例挂起观察。
    private static (ModuleHostOrchestrator Orch, TaskCompletionSource Gate) NewOrchestrator(
        StubCommandExecutor executor, InMemoryAuditSink audit,
        long memoryLimitBytes = 0,
        Func<int, CancellationToken, Task<long?>>? rssReader = null,
        TimeSpan? cooldown = null,
        bool holdDrain = false)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!holdDrain)
            gate.SetResult(); // 默认放行：仅「排空中」用例挂起观察
        return (new ModuleHostOrchestrator(executor, new ModuleHostOptions
        {
            MemoryLimitBytes = memoryLimitBytes,
            DrainingTimeout = TimeSpan.FromMilliseconds(200), // StubPid 非真实进程：等待立即/快速返回
            RestartCooldown = cooldown ?? TimeSpan.Zero,
            RequestDrain = _ => gate.Task,
        }, rssReader, audit), gate);
    }

    [Fact]
    public async Task Drain_Should_Notify_Wait_And_Kill()
    {
        var executor = new StubCommandExecutor();
        var (orch, gate) = NewOrchestrator(executor, new InMemoryAuditSink(), holdDrain: true);
        var host = await orch.SpawnModuleHostAsync("declarative", "m.json", "tok", CancellationToken.None);
        host.Succeeded.Should().BeTrue();
        var hostId = host.Value!;

        var drain = Task.Run(() => orch.DrainAsync(hostId, CancellationToken.None));
        await Task.Delay(50); // 进入排空（已摘除、等 drain 通知）

        // 排空中：心跳不得把宿主回登记（防摘除决策被滞后心跳撤销）。
        orch.RegisterHeartbeat(hostId, StubCommandExecutor.StubPid);
        orch.ActiveHosts().Should().BeEmpty();

        gate.SetResult();
        await drain;

        executor.KillCount.Should().Be(1); // 强杀兜底（进程已死则无害）
        orch.ActiveHosts().Should().BeEmpty();
    }

    [Fact]
    public async Task MemoryOverLimit_Should_Audit_Drain_And_Respawn()
    {
        var executor = new StubCommandExecutor();
        var audit = new InMemoryAuditSink();
        var (orch, _) = NewOrchestrator(executor, audit,
            memoryLimitBytes: 100, rssReader: (_, _) => Task.FromResult<long?>(1000));
        var host = await orch.SpawnModuleHostAsync("declarative", "m.json", "tok", CancellationToken.None);
        var oldId = host.Value!;

        var restarted = await orch.EnforceMemoryLimitsAsync(CancellationToken.None);

        restarted.Should().Be(1);
        executor.SpawnCount.Should().Be(2); // 原拉起 + 超限重建
        executor.KillCount.Should().Be(1); // 旧宿主排空回收
        audit.Events.Should().ContainSingle(e => e.Action == "ModuleHostRestart");

        var active = orch.ActiveHosts();
        active.Should().ContainSingle().Which.Should().NotBe(oldId); // 新宿主顶替（任务随清单重建）
    }

    [Fact]
    public async Task UnderLimit_Or_NoReader_Should_DoNothing()
    {
        var executor = new StubCommandExecutor();
        var (orch, _) = NewOrchestrator(executor, new InMemoryAuditSink(),
            memoryLimitBytes: 100, rssReader: (_, _) => Task.FromResult<long?>(50L));
        await orch.SpawnModuleHostAsync("declarative", "m.json", "tok", CancellationToken.None);

        (await orch.EnforceMemoryLimitsAsync(CancellationToken.None)).Should().Be(0);
        executor.SpawnCount.Should().Be(1);

        // 无采集面（rssReader=null）：阈值虽配置也不检查。
        var orch2 = new ModuleHostOrchestrator(new StubCommandExecutor(),
            new ModuleHostOptions { MemoryLimitBytes = 100 }, rssReader: null, audit: new InMemoryAuditSink());
        (await orch2.EnforceMemoryLimitsAsync(CancellationToken.None)).Should().Be(0);
    }

    [Fact]
    public async Task Cooldown_Should_Prevent_RestartStorm()
    {
        var executor = new StubCommandExecutor();
        var (orch, _) = NewOrchestrator(executor, new InMemoryAuditSink(),
            memoryLimitBytes: 100, rssReader: (_, _) => Task.FromResult<long?>(1000),
            cooldown: TimeSpan.FromHours(1));
        await orch.SpawnModuleHostAsync("declarative", "m.json", "tok", CancellationToken.None);

        (await orch.EnforceMemoryLimitsAsync(CancellationToken.None)).Should().Be(1);
        (await orch.EnforceMemoryLimitsAsync(CancellationToken.None)).Should().Be(0); // 冷却中
        executor.SpawnCount.Should().Be(2); // 无第二次重建
    }
}
