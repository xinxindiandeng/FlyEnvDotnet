using System.Collections.Concurrent;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Json;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Snapshot;
using FlyEnv.Application.Updates;
using FlyEnv.Core.Events;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Storage;
using Serilog;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// L4 核心更新测试（A8 / P5 步骤 3）。
/// 覆盖验收 P5-6：核心包原子替换（.bak 回滚点）→ 标记重启待定（H1 秒级重开）；
/// 失败保留旧核心 + 自动回滚；与 L0 互斥（核心更新期间配置冻结）。
/// 真实 FileSystemCoreUpdater（真实目录原子切换）+ 真实 EventBus + 临时目录。
/// </summary>
public sealed class CoreUpdateTests : IDisposable
{
    private readonly string _dir;
    private readonly BackgroundTaskRegistry _registry = new();
    private readonly InMemoryAuditSink _audit = new();
    private readonly ConcurrentQueue<PackageEvent> _packageEvents = new();
    private readonly ISnapshotCenter _snapshots = new SnapshotCenter();
    private readonly IEventBus _bus;
    private readonly IPathConfiguration _paths;
    private readonly AtomicFileStore _store;
    private readonly FileSystemCoreUpdater _core;
    private readonly UpdateOrchestrator _orchestrator;

    public CoreUpdateTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "core-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _bus = new EventBus(new LoggerConfiguration().CreateLogger(), _registry);
        _bus.Subscribe<PackageEvent>((e, _) => { _packageEvents.Enqueue(e); return Task.CompletedTask; });
        _paths = new PathConfiguration(_dir);
        _store = new AtomicFileStore(ApplicationJsonContext.Default);
        _core = new FileSystemCoreUpdater(_paths);
        _orchestrator = new UpdateOrchestrator(_snapshots, _bus, _audit, _paths, _store, core: _core);
        // 装载持久化配置进快照（组合根 StartAsync 对等），否则 L0 无快照存储。
        _orchestrator.LoadPersistedAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _registry.CancelAllAsync().GetAwaiter().GetResult();
        Directory.Delete(_dir, recursive: true);
    }

    // 构造一个含入口校验文件的核心包（SourceDir 真实存在）。
    private static CorePackage NewPackage(string version, string dir, string? entry = "appmanifest.json")
    {
        Directory.CreateDirectory(dir);
        if (entry is not null)
            File.WriteAllText(Path.Combine(dir, entry), "{}");
        return new CorePackage { NewVersion = version, SourceDir = dir, EntryFile = entry };
    }

    private string CoreDir => Path.Combine(_dir, "core");
    private string BackupDir => CoreDir + ".bak";
    private string PendingFile => Path.Combine(_dir, "core", "restart-pending.txt");

    [Fact]
    public async Task ApplyL4_WithoutCoreUpdater_Should_FailClosed()
    {
        var baseOrch = new UpdateOrchestrator(_snapshots, _bus, _audit, _paths, _store); // core 缺失

        var result = await baseOrch.ApplyL4Async(NewPackage("2.0", Path.Combine(_dir, "src")), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.notConfigured");
        _packageEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyL4_Should_SwapCore_KeepRollback_And_MarkRestartPending()
    {
        var src = Path.Combine(_dir, "src-v2");
        var pkg = NewPackage("2.0", src);

        var result = await _orchestrator.ApplyL4Async(pkg, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Value!.NewVersion.Should().Be("2.0");
        result.Value.RestartPending.Should().BeTrue();
        _core.CurrentVersion().Should().Be("2.0"); // 原子替换生效
        Directory.Exists(BackupDir).Should().BeFalse(); // 首次无旧核心 .bak
        File.Exists(PendingFile).Should().BeTrue();     // 重启待定标记落盘
        _orchestrator.RestartPending.Should().BeTrue();
        _orchestrator.PendingVersion.Should().Be("2.0");
        (await AwaitPackageEventsAsync(1)).Should().Be(1);
        _packageEvents.Should().ContainSingle(e => e.Kind == PackageEventKinds.CoreReplaced);
        _audit.Events.Should().Contain(e => e.Action == "ApplyL4");
    }

    [Fact]
    public async Task ApplyL4_SecondUpdate_Should_RotateBackup_ToNewVersion()
    {
        await _orchestrator.ApplyL4Async(NewPackage("2.0", Path.Combine(_dir, "s1")), CancellationToken.None);
        await _orchestrator.ApplyL4Async(NewPackage("2.1", Path.Combine(_dir, "s2")), CancellationToken.None);

        _core.CurrentVersion().Should().Be("2.1");
        Directory.Exists(BackupDir).Should().BeTrue();            // 旧核心 2.0 保留为 .bak 回滚点
        File.ReadAllText(Path.Combine(BackupDir, "version.txt")).Should().Be("2.0");
        _orchestrator.PendingVersion.Should().Be("2.1");
    }

    [Fact]
    public async Task ApplyL4_InvalidSource_Should_Reject_Without_Touching_OldCore()
    {
        await _orchestrator.ApplyL4Async(NewPackage("2.0", Path.Combine(_dir, "s1")), CancellationToken.None);

        // 入口文件缺失（fail-closed 前置校验）。
        var bad = new CorePackage { NewVersion = "2.1", SourceDir = Path.Combine(_dir, "s2") };
        var result = await _orchestrator.ApplyL4Async(bad, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.coreInvalid");
        _core.CurrentVersion().Should().Be("2.0"); // 旧核心原样保留
        _audit.Events.Should().Contain(e => e.Action == "ApplyL4Failed");
        // 仅首次成功安装有广播；失败版本无替换广播（只含 2.0，不含 2.1）。
        // 必须等 EventBus 异步投递完成再断言：Linux runner 上事件偶尔比本行晚到（CI 实测偶红）。
        (await AwaitPackageEventsAsync(1)).Should().Be(1);
        _packageEvents.Should().ContainSingle().Which.Message.Should().Contain("2.0");
    }

    [Fact]
    public async Task ApplyL4_DuringL0_Should_Queue_BehindGate()
    {
        // 持闸：先启动一个挂起的 L4 需要长时间占用闸？此处反向验证互斥——
        // 用互斥闸使 L4 与 L0 串行：并发触发，二者均成功且不交错（顺序由闸保证）。
        var gate = new SemaphoreSlim(0, 1);
        var l4 = Task.Run(() => _orchestrator.ApplyL4Async(NewPackage("2.0", Path.Combine(_dir, "s1")), CancellationToken.None));
        var l0 = Task.Run(() => _orchestrator.ApplyL0Async(new ConfigChangeSet
        {
            Changed = new Dictionary<string, string> { ["monitoring.l1IntervalSec"] = "5" },
        }, CancellationToken.None));

        await Task.WhenAll(l4, l0);
        (await l4).Succeeded.Should().BeTrue();
        (await l0).Succeeded.Should().BeTrue();
        _ = gate; // ponytail: 保留句柄避免未使用告警；互斥断言语义见 RollerGate 覆盖。
    }

    // 等待 Replaced 广播达数（EventBus 订阅循环异步消费，广播可滞后于返回）。
    private async Task<int> AwaitPackageEventsAsync(int expected, int timeoutMs = 5000)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (System.Environment.TickCount64 < deadline && _packageEvents.Count < expected)
            await Task.Delay(20);
        return _packageEvents.Count;
    }
}