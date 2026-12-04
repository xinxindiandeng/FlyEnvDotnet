using System.Collections.Concurrent;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Json;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Orchestration;
using FlyEnv.Application.Snapshot;
using FlyEnv.Application.Updates;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Json;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Storage;
using FlyEnv.Ipc.Protocol;
using Serilog;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// A10 滚动替换 + L2/L3 滚动更新测试（P5 步骤 2）。
/// 覆盖验收：P5-3（新实例就绪后旧实例 draining）、P5-4（失败保留旧实例/自动回滚）、
/// P5-7（draining 期间配置冻结=与 L0 互斥）；以及协议兼容 fail-closed、回滚点修剪。
/// 真实依赖（真实 ModuleHostOrchestrator + StubCommandExecutor + 真实 PackageStore），P12 无 mock 框架。
/// </summary>
public sealed class RollingUpdateTests : IDisposable
{
    private readonly string _dir;
    private readonly BackgroundTaskRegistry _registry = new();
    private readonly InMemoryAuditSink _audit = new();
    private readonly ConcurrentQueue<PackageEvent> _packageEvents = new();
    private readonly ISnapshotCenter _snapshots = new SnapshotCenter();
    private readonly IEventBus _bus;
    private readonly PathConfiguration _paths;
    private readonly AtomicFileStore _store;
    private readonly IPackageStore _packages;

    /// <summary>建临时目录：真实包索引 + 真实事件总线。</summary>
    public RollingUpdateTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "rolling-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _bus = new EventBus(new LoggerConfiguration().CreateLogger(), _registry);
        _bus.Subscribe<PackageEvent>((e, _) => { _packageEvents.Enqueue(e); return Task.CompletedTask; });
        _paths = new PathConfiguration(_dir);
        _store = new AtomicFileStore(ApplicationJsonContext.Default); // 配置持久化（UpdateOrchestrator 用）
        // 包索引序列化须走 FlyEnvJsonContext（PackageIndex 元数据在此上下文，组合根同款装配）。
        _packages = new PackageStore(
            new AtomicFileStore(FlyEnvJsonContext.Default),
            Path.Combine(_dir, "packages.json"), FlyEnvJsonContext.Default);
    }

    /// <summary>清理临时目录与后台任务。</summary>
    public void Dispose()
    {
        _registry.CancelAllAsync().GetAwaiter().GetResult();
        Directory.Delete(_dir, recursive: true);
    }

    // ---------------- 协议兼容（A10 前置，fail-closed） ----------------

    [Theory]
    [InlineData("1", true)]      // 精确当前主版本
    [InlineData("^1", true)]     // 脱字符范围
    [InlineData("v1", true)]     // 前导 v 容忍
    [InlineData(">=1", true)]    // 显式 >=
    [InlineData("1.0", true)]    // 当前 "1" = 1.0，次版本恰好满足
    [InlineData("1.1", false)]   // 当前次版本不足
    [InlineData("^1.2", false)]
    [InlineData(">=1.5", false)]
    [InlineData("2", false)]     // 跨主版本不兼容
    [InlineData("garbage", false)] // 非法表达式拒绝
    [InlineData("", false)]
    [InlineData("1.2.3", false)] // 仅支持两级版本
    public void Satisfies_Should_FailClosed_On_Requirements(string requires, bool expected)
        => ProtocolCompatibility.Satisfies(requires).Should().Be(expected);

    [Theory]
    [InlineData("1", "1", true)]
    [InlineData("1.1", "1", true)]  // 服务端次版本更高 = 向后兼容旧客户端
    [InlineData("1", "1.1", false)] // 服务端次版本落后
    [InlineData("2", "1", false)]   // 跨主版本
    [InlineData("x", "x", true)]    // 非法版本：严格相等兜底
    [InlineData("x", "y", false)]
    public void IsCompatible_Should_Negotiate_BackwardCompat(string server, string client, bool expected)
        => ProtocolCompatibility.IsCompatible(server, client).Should().Be(expected);

    // ---------------- 宿主级滚动替换（真实 ModuleHostOrchestrator） ----------------

    [Fact]
    public async Task Replace_WhenReady_Should_DrainOld_And_SwapToNew()
    {
        var executor = new StubCommandExecutor();
        var orch = NewHostOrchestrator(executor);
        var oldId = (await orch.SpawnModuleHostAsync("declarative", "old.json", "tok", CancellationToken.None)).Value!;

        // 后台发起替换；新宿主出现后注册心跳 = 握手就绪（A10 五段式第 3 段）。
        var replace = Task.Run(() => orch.ReplaceAsync(oldId, "new.json", "tok2", null, CancellationToken.None));
        var newId = await AwaitSecondHostAsync(orch, oldId);
        orch.RegisterHeartbeat(newId, StubCommandExecutor.StubPid);
        var result = await replace;

        result.Succeeded.Should().BeTrue();
        result.Value.Should().Be(newId);
        orch.ActiveHosts().Should().ContainSingle().Which.Should().Be(newId); // 旧宿主已排空
        executor.SpawnCount.Should().Be(2); // 旧 + 新
        executor.KillCount.Should().Be(1);  // 旧宿主排空强杀兜底
    }

    [Fact]
    public async Task Replace_WhenNotReady_Should_RecycleNew_And_KeepOld()
    {
        var executor = new StubCommandExecutor();
        var orch = NewHostOrchestrator(executor, readyTimeout: TimeSpan.FromMilliseconds(150));
        var oldId = (await orch.SpawnModuleHostAsync("declarative", "old.json", "tok", CancellationToken.None)).Value!;

        // 不注册心跳：新宿主握手超时（验收 P5-4 失败保留旧实例）。
        var result = await orch.ReplaceAsync(oldId, "new.json", "tok2", null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.orchestrator.hostNotReady");
        orch.ActiveHosts().Should().ContainSingle().Which.Should().Be(oldId); // 旧实例原样保留
        executor.SpawnCount.Should().Be(2);
        executor.KillCount.Should().Be(1); // 新宿主已回收
    }

    [Fact]
    public async Task Replace_WithIncompatibleProtocol_Should_Reject_Before_Spawn()
    {
        var executor = new StubCommandExecutor();
        var orch = NewHostOrchestrator(executor);
        var oldId = (await orch.SpawnModuleHostAsync("declarative", "old.json", "tok", CancellationToken.None)).Value!;

        var result = await orch.ReplaceAsync(oldId, "new.json", "tok2", "9", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.orchestrator.protocolIncompatible");
        executor.SpawnCount.Should().Be(1); // 预检拒绝：未拉起新宿主
        orch.ActiveHosts().Should().ContainSingle().Which.Should().Be(oldId);
    }

    // ---------------- ApplyL2L3 编排（stub 生命周期/宿主 + 真实包索引） ----------------

    [Fact]
    public async Task L2L3_WithoutDependencies_Should_FailClosed()
    {
        var orch = new UpdateOrchestrator(_snapshots, _bus, _audit, _paths, _store); // 未装配可选依赖

        var result = await orch.ApplyL2L3Async(new UpdatePackage
        {
            Flag = ModuleFlags.Redis,
            NewVersion = "1.1",
            IsServicePackage = true,
        }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.notConfigured");
    }

    [Fact]
    public async Task L3_NotInstalled_Should_Reject_Without_Touching_Running()
    {
        var lifecycle = new StubLifecycleCoordinator { /* running 未设置 = 无旧版本 */ };
        await RegisterInstalledAsync(ModuleFlags.Redis, "1.0");
        var orch = NewOrchestrator(lifecycle, new StubHostOrchestrator());

        var result = await orch.ApplyL2L3Async(new UpdatePackage
        {
            Flag = ModuleFlags.Redis,
            NewVersion = "9.9", // 未安装
            IsServicePackage = true,
        }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.packageNotInstalled");
        lifecycle.SwitchCalls.Should().Be(0); // 前置校验拦截，不动运行实例
        _packageEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task L3_SwitchSuccess_Should_Broadcast_And_PruneRollbackPoints()
    {
        var flag = ModuleFlags.Redis;
        var lifecycle = new StubLifecycleCoordinator();
        lifecycle.SetRunning(flag, "1.0"); // 当前运行 1.0
        await RegisterInstalledAsync(flag, "1.0", "1.1", "1.2", "1.3");
        var orch = NewOrchestrator(lifecycle, new StubHostOrchestrator());

        var result = await orch.ApplyL2L3Async(new UpdatePackage
        {
            Flag = flag,
            NewVersion = "1.3",
            IsServicePackage = true,
        }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        lifecycle.SwitchCalls.Should().Be(1);
        lifecycle.GetRuntimeState(flag)!.Version.Should().Be("1.3");
        // 广播（订阅循环异步消费，先等达）+ 审计。
        (await AwaitPackageEventsAsync(1)).Should().Be(1);
        _packageEvents.Should().ContainSingle(e => e.Kind == PackageEventKinds.Replaced)
            .Which.Message.Should().Be("redis@1.3");
        _audit.Events.Should().Contain(e => e.Action == "ApplyL2L3");
        // 回滚点修剪：运行 1.3 + 最近 2 版（1.3/1.2），1.1/1.0 目录与索引均已清除。
        var remaining = (await _packages.ListAsync(flag, CancellationToken.None)).Select(e => e.Identity.Version).ToList();
        remaining.OrderBy(v => v).Should().BeEquivalentTo(new[] { "1.2", "1.3" });
        Directory.Exists(ExtractDir(flag, "1.0")).Should().BeFalse();
        Directory.Exists(ExtractDir(flag, "1.1")).Should().BeFalse();
    }

    [Fact]
    public async Task L3_SwitchFailure_WithServiceDown_Should_AutoRollback()
    {
        var flag = ModuleFlags.Redis;
        var lifecycle = new StubLifecycleCoordinator();
        lifecycle.SetRunning(flag, "1.0");
        await RegisterInstalledAsync(flag, "1.0", "1.1");
        // 模拟切换失败且服务停摆：旧版已停、新版未起（运行态被清空）。
        lifecycle.OnSwitch = (f, _) =>
        {
            lifecycle.ClearRunning(f);
            return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.startFailed"),
                Message = "boom",
            }));
        };
        var orch = NewOrchestrator(lifecycle, new StubHostOrchestrator());

        var result = await orch.ApplyL2L3Async(new UpdatePackage
        {
            Flag = flag,
            NewVersion = "1.1",
            IsServicePackage = true,
        }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        lifecycle.StartCalls.Should().Be(1); // 自动回滚拉起旧版本
        lifecycle.LastStartVersion.Should().Be("1.0");
        lifecycle.GetRuntimeState(flag)!.Version.Should().Be("1.0"); // 服务已恢复旧版本
        _audit.Events.Should().Contain(e => e.Action == "AutoRollback");
        _audit.Events.Should().Contain(e => e.Action == "ApplyL2L3Failed"); // 失败留痕（验收 P5-4）
    }

    [Fact]
    public async Task L2_HostReplace_Should_PassManifest_Token_Protocol()
    {
        var flag = ModuleFlags.Node;
        var lifecycle = new StubLifecycleCoordinator();
        lifecycle.SetRunning(flag, "1.0");
        await RegisterInstalledAsync(flag, "1.0", "1.1", "1.2", "1.3");
        var hosts = new StubHostOrchestrator();
        var orch = NewOrchestrator(lifecycle, hosts);

        var result = await orch.ApplyL2L3Async(new UpdatePackage
        {
            Flag = flag,
            NewVersion = "1.3",
            IsServicePackage = false, // L2 扩展 = 宿主级替换
            ManifestPath = "new-manifest.json",
            Token = "tok-new",
            RequiresProtocol = "^1",
        }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        hosts.ReplaceCalls.Should().Be(1);
        hosts.LastManifest.Should().Be("new-manifest.json");
        hosts.LastToken.Should().Be("tok-new");
        hosts.LastRequires.Should().Be("^1");
        (await AwaitPackageEventsAsync(1)).Should().Be(1);
        _packageEvents.Should().ContainSingle(e => e.Kind == PackageEventKinds.Replaced);
        // L2 修剪：无运行版本参与，仅保留最近 2 个已安装版本。
        var remaining = (await _packages.ListAsync(flag, CancellationToken.None)).Select(e => e.Identity.Version).ToList();
        remaining.OrderBy(v => v).Should().BeEquivalentTo(new[] { "1.2", "1.3" });
    }

    [Fact]
    public async Task L0_DuringRolling_Should_Queue_BehindGate()
    {
        var flag = ModuleFlags.Redis;
        var lifecycle = new StubLifecycleCoordinator();
        lifecycle.SetRunning(flag, "1.0");
        await RegisterInstalledAsync(flag, "1.1");
        var gate = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lifecycle.OnSwitch = (_, _) => gate.Task; // 切换挂起 = draining 进行中
        var orch = NewOrchestrator(lifecycle, new StubHostOrchestrator());
        await orch.LoadPersistedAsync(CancellationToken.None);

        var rolling = Task.Run(() => orch.ApplyL2L3Async(new UpdatePackage
        {
            Flag = flag, NewVersion = "1.1", IsServicePackage = true,
        }, CancellationToken.None));
        await UntilAsync(() => lifecycle.SwitchCalls >= 1); // 已进入切换（闸被持有）

        // draining 期间 L0 配置热更须排队等待（验收 P5-7 配置冻结，不撕裂）。
        var l0 = Task.Run(() => orch.ApplyL0Async(new ConfigChangeSet
        {
            Changed = new Dictionary<string, string> { ["monitoring.l1IntervalSec"] = "5" },
        }, CancellationToken.None));
        await Task.Delay(150);
        l0.IsCompleted.Should().BeFalse();

        gate.SetResult(OperationResult.Ok()); // 切换完成 → 释放闸
        (await rolling).Succeeded.Should().BeTrue();
        (await l0).Succeeded.Should().BeTrue(); // 排队后执行成功
    }

    // ---------------- 构造辅助 ----------------

    // 真实宿主编排器（Stub 执行器 + 短就绪/排空超时保证测试确定性）。
    private static ModuleHostOrchestrator NewHostOrchestrator(
        StubCommandExecutor executor, TimeSpan? readyTimeout = null)
        => new(executor, new ModuleHostOptions
        {
            ReadyTimeout = readyTimeout ?? TimeSpan.FromSeconds(5),
            DrainingTimeout = TimeSpan.FromMilliseconds(100),
            RequestDrain = _ => Task.CompletedTask,
        });

    // 装配滚动更新编排器（真实快照/总线/审计 + 可换 stub 协作件）。
    private UpdateOrchestrator NewOrchestrator(ILifecycleCoordinator lifecycle, IModuleHostOrchestrator hosts)
        => new(_snapshots, _bus, _audit, _paths, _store, hosts, lifecycle, _packages);

    // 登记一批已安装版本（含真实解压目录，供修剪断言）。
    private async Task RegisterInstalledAsync(ModuleFlag flag, params string[] versions)
    {
        foreach (var v in versions)
        {
            var dir = ExtractDir(flag, v);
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

    // 模块版本的解压目录约定（修剪后应删除）。
    private string ExtractDir(ModuleFlag flag, string version)
        => Path.Combine(_dir, "modules", flag.Name, version);

    // 等待表出现第二个宿主（ReplaceAsync 拉起新宿主后、等就绪前的时间窗）。
    private static async Task<string> AwaitSecondHostAsync(ModuleHostOrchestrator orch, string oldId)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var second = orch.ActiveHosts().FirstOrDefault(h => h != oldId);
            if (second is not null)
                return second;
            await Task.Delay(20);
        }
        throw new TimeoutException("新宿主未在窗口内出现");
    }

    // 轮询至条件成立（stub 计数无通知机制，用短轮询代替）。
    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException("条件未在窗口内成立");
            await Task.Delay(20);
        }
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
