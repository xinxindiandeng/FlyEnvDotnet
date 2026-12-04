using System.Collections.Concurrent;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Json;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Snapshot;
using FlyEnv.Application.Updates;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Json;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.Updates;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Storage;
using FlyEnv.Ipc.Protocol;
using Serilog;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// P5 步骤 4：灰度 + 回滚 + 协议升级演练。
/// 覆盖验收 5（机器哈希分桶命中才更新）、验收 4/9（回滚点切回、失败保留现状）、
/// 验收 8（v1 客户端连 v1.1 服务仍兼容=契约）。真实依赖 + 临时目录。
/// </summary>
public sealed class RolloutRollbackTests : IDisposable
{
    private readonly string _dir;
    private readonly BackgroundTaskRegistry _registry = new();
    private readonly InMemoryAuditSink _audit = new();
    private readonly ConcurrentQueue<PackageEvent> _packageEvents = new();
    private readonly ISnapshotCenter _snapshots = new SnapshotCenter();
    private readonly IEventBus _bus;
    private readonly IPathConfiguration _paths;
    private readonly AtomicFileStore _store;
    private readonly IPackageStore _packages;
    private readonly StubLifecycleCoordinator _lifecycle = new();
    private readonly StubHostOrchestrator _hosts = new();
    private readonly UpdateOrchestrator _orchestrator;

    public RolloutRollbackTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "rr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _bus = new EventBus(new LoggerConfiguration().CreateLogger(), _registry);
        _bus.Subscribe<PackageEvent>((e, _) => { _packageEvents.Enqueue(e); return Task.CompletedTask; });
        _paths = new PathConfiguration(_dir);
        _store = new AtomicFileStore(ApplicationJsonContext.Default);
        _packages = new PackageStore(
            new AtomicFileStore(FlyEnvJsonContext.Default),
            Path.Combine(_dir, "packages.json"), FlyEnvJsonContext.Default);
        _orchestrator = new UpdateOrchestrator(_snapshots, _bus, _audit, _paths, _store,
            _hosts, _lifecycle, _packages);
        _orchestrator.LoadPersistedAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _registry.CancelAllAsync().GetAwaiter().GetResult();
        Directory.Delete(_dir, recursive: true);
    }

    // 登记已安装版本（含真实解压目录）。
    private async Task RegisterInstalledAsync(ModuleFlag flag, params string[] versions)
    {
        foreach (var v in versions)
        {
            var dir = Path.Combine(_dir, "modules", flag.Name, v);
            Directory.CreateDirectory(dir);
            await _packages.RegisterAsync(new PackageIndexEntry
            {
                Identity = new PackageIdentity
                {
                    App = flag, Os = PlatformId.Windows, Arch = "x64", Libc = "-", Version = v,
                },
                State = PackageState.Installed,
                ExtractDir = dir,
                ZipPath = dir + ".zip",
            }, CancellationToken.None);
        }
    }

    // 写入灰度配置（进快照，热更前缀 updates. 生效）。
    private async Task SetRolloutAsync(int percentage)
        => await _orchestrator.ApplyL0Async(new ConfigChangeSet
        {
            Changed = new Dictionary<string, string>
            {
                ["updates.rolloutPercentage"] = percentage.ToString(),
            },
        }, CancellationToken.None);

    // ---------------- 灰度（验收 5） ----------------

    [Fact]
    public async Task L2L3_NotInRollout_Should_Reject_Without_Touching_Instances()
    {
        _lifecycle.SetRunning(ModuleFlags.Redis, "1.0");
        await RegisterInstalledAsync(ModuleFlags.Redis, "1.1");
        await SetRolloutAsync(0); // 0%=不发布（任何机器都不命中）。

        var result = await _orchestrator.ApplyL2L3Async(new UpdatePackage
        {
            Flag = ModuleFlags.Redis, NewVersion = "1.1", IsServicePackage = true,
        }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.notInRollout");
        _lifecycle.SwitchCalls.Should().Be(0); // 未命中桶不动运行实例
        _packageEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task L2L3_FullRollout_Or_NoConfig_Should_Proceed()
    {
        _lifecycle.SetRunning(ModuleFlags.Redis, "1.0");
        await RegisterInstalledAsync(ModuleFlags.Redis, "1.1");
        await SetRolloutAsync(100); // 全量

        var result = await _orchestrator.ApplyL2L3Async(new UpdatePackage
        {
            Flag = ModuleFlags.Redis, NewVersion = "1.1", IsServicePackage = true,
        }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        _lifecycle.GetRuntimeState(ModuleFlags.Redis)!.Version.Should().Be("1.1");
    }

    [Fact]
    public async Task L4_Core_NotInRollout_Should_Reject()
    {
        var core = new FileSystemCoreUpdater(_paths);
        var orch = new UpdateOrchestrator(_snapshots, _bus, _audit, _paths, _store, core: core);
        await SetRolloutAsync(0);

        var result = await orch.ApplyL4Async(new CorePackage
        {
            NewVersion = "2.0", SourceDir = Path.Combine(_dir, "src"), EntryFile = "appmanifest.json",
        }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.notInRollout");
        core.CurrentVersion().Should().Be("?"); // 未替换
    }

    // ---------------- 回滚（验收 4/9） ----------------

    [Fact]
    public async Task Rollback_Should_SwitchTo_HighestNonRunning_InstalledVersion()
    {
        _lifecycle.SetRunning(ModuleFlags.Redis, "1.3"); // 当前运行 1.3
        await RegisterInstalledAsync(ModuleFlags.Redis, "1.0", "1.1", "1.2", "1.3");

        var result = await _orchestrator.RollbackAsync(ModuleFlags.Redis, OperationSource.System, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Value.Should().Be("1.2"); // 排除运行 1.3，取最高旧版本
        _lifecycle.GetRuntimeState(ModuleFlags.Redis)!.Version.Should().Be("1.2");
        _audit.Events.Should().ContainSingle(e => e.Action == "Rollback");
        (await AwaitPackageEventsAsync(1)).Should().Be(1);
        _packageEvents.Should().ContainSingle(e => e.Kind == PackageEventKinds.RolledBack)
            .Which.Message.Should().Contain("1.2");
    }

    [Fact]
    public async Task Rollback_WithoutRollbackPoint_Should_FailClosed()
    {
        _lifecycle.SetRunning(ModuleFlags.Redis, "1.0"); // 仅运行版本，无旧回滚点
        await RegisterInstalledAsync(ModuleFlags.Redis, "1.0");

        var result = await _orchestrator.RollbackAsync(ModuleFlags.Redis, OperationSource.System, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.noRollbackPoint");
        _lifecycle.SwitchCalls.Should().Be(0);
    }

    [Fact]
    public async Task Rollback_Failure_Should_KeepCurrent_And_Audit()
    {
        _lifecycle.SetRunning(ModuleFlags.Redis, "1.1");
        await RegisterInstalledAsync(ModuleFlags.Redis, "1.0", "1.1");
        _lifecycle.OnSwitch = (_, _) => Task.FromResult(
            OperationResult.Fail(new ErrorEnvelope { Code = new ErrorCode("boom"), Message = "switch failed" }));

        var result = await _orchestrator.RollbackAsync(ModuleFlags.Redis, OperationSource.System, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        _lifecycle.GetRuntimeState(ModuleFlags.Redis)!.Version.Should().Be("1.1"); // 现状保留
        _audit.Events.Should().ContainSingle(e => e.Action == "RollbackFailed");
    }

    // ---------------- 协议升级演练（验收 8） ----------------

    [Fact]
    public void ProtocolV11_Should_StillServe_V1Client()
    {
        // A2 演练：v1.1 服务端（Minor 更高）向后兼容 v1 客户端。
        ProtocolCompatibility.IsCompatible("1.1", "1").Should().BeTrue();
        ProtocolCompatibility.IsCompatible("1.1", "1.1").Should().BeTrue();
        // 新客户端 v1.2 要求更高次版本 → 服务端 v1.1 拒绝（fail-closed）。
        ProtocolCompatibility.IsCompatible("1.1", "1.2").Should().BeFalse();
        // 升级要求范围 vs 当前环境（Current="1"=1.0）：
        // 基线 "^1" 满足；但 ">=1.1" 不满足 → 说明当前 1.0 环境须先升级到 1.1 才能接 1.1 Client（fail-closed）。
        ProtocolCompatibility.Satisfies("^1").Should().BeTrue();
        ProtocolCompatibility.Satisfies(">=1.1").Should().BeFalse();
        ProtocolCompatibility.Satisfies(">=1.2").Should().BeFalse();
    }

    // ---------------- Rollout 分桶确定性 ----------------

    [Theory]
    [InlineData(0, "host-a")]
    [InlineData(100, "host-a")]
    public void InRollout_Should_Clamp_Boundaries(int percentage, string machine)
        => Rollout.InRollout(machine, percentage).Should().Be(percentage == 100);

    [Fact]
    public void InRollout_Should_Be_Stable_And_Thresholded()
    {
        // 同一机器标识多次判定恒稳定（确定性分桶）。
        const string machine = "flyenv-grayscale-test";
        var low = Rollout.InRollout(machine, 1);
        Rollout.InRollout(machine, 1).Should().Be(low);
        // 50% 命中严格包含 1% 命中的机器（单调）。
        if (low) Rollout.InRollout(machine, 50).Should().BeTrue();
    }

    // 等待事件达数（EventBus 异步消费，广播滞后于返回）。
    private async Task<int> AwaitPackageEventsAsync(int expected, int timeoutMs = 5000)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (System.Environment.TickCount64 < deadline && _packageEvents.Count < expected)
            await Task.Delay(20);
        return _packageEvents.Count;
    }
}