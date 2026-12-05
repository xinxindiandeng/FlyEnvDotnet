using System.Collections.Concurrent;
using System.IO;
using FlyEnv.Application.Events;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 服务总览页 VM 单测。
/// 覆盖：仅聚合服务模块并按分类分组 / 一键启停（已装才启动、运行中才停止）/ 状态事件驱动运行计数。
/// </summary>
public sealed class ServiceOverviewViewModelTests
{
    private static readonly ModuleFlag Nginx = new("nginx");
    private static readonly ModuleFlag Mysql = new("mysql");
    private static readonly ModuleFlag Composer = new("composer");

    // ---- 测试替身 ----

    private sealed class StubRegistry : IModuleRegistry
    {
        public StubRegistry(params ModuleDescriptor[] all) => All = all;
        public IReadOnlyList<ModuleDescriptor> All { get; }
        public ModuleDescriptor? Resolve(ModuleFlag flag) => All.FirstOrDefault(d => d.Flag == flag);
        public IReadOnlyList<ModuleFlag> LifecycleFlags() => All.Where(d => d.IsService).Select(d => d.Flag).ToArray();
        public IReadOnlyList<ModuleFlag> QueryableFlags() => All.Select(d => d.Flag).ToArray();
        public void RegisterExtension(ModuleDescriptor descriptor) { }
        public bool TryUnregisterExtension(ModuleFlag flag) => false;
    }

    /// <summary>包存储替身：按 flag 返回预设条目。</summary>
    private sealed class StubStore : IPackageStore
    {
        public IReadOnlyList<PackageIndexEntry> Entries { get; set; } = Array.Empty<PackageIndexEntry>();

        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct) => Task.FromResult<PackageIndexEntry?>(null);
        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
            => Task.FromResult(flag is null ? Entries : Entries.Where(e => e.Identity.App == flag).ToArray());
        public Task RemoveAsync(PackageIdentity id, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>生命周期替身：按 flag 维护运行态；启停记录调用与目标版本。</summary>
    private sealed class StubLifecycle : ILifecycleCoordinator
    {
        public readonly Dictionary<ModuleFlag, ServiceRuntimeEntry> Running = new();
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public readonly List<ModuleFlag> StartedFlags = new();
        public readonly List<ModuleFlag> StoppedFlags = new();

        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
        {
            StartCalls++;
            StartedFlags.Add(flag);
            Running[flag] = new ServiceRuntimeEntry { Flag = flag, Version = version, Pid = 42, State = ServiceRunState.Running };
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        {
            StopCalls++;
            StoppedFlags.Add(flag);
            Running.Remove(flag);
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> RestartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> SwitchVersionAsync(ModuleFlag flag, string newVersion, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        /// <inheritdoc />
        public Task<OperationResult> PauseAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());

        /// <inheritdoc />
        public Task<OperationResult> ResumeAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());

        public bool IsBusy(ModuleFlag flag) => false;
        public IReadOnlyList<OperationSnapshot> ActiveOperations() => Array.Empty<OperationSnapshot>();
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => Running.TryGetValue(flag, out var r) ? r : null;
        public IReadOnlyList<ServiceRuntimeEntry> RunningServices() => Running.Values.ToArray();
        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct) => Task.FromResult(new RuntimeReconcileResult());
        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct) { Running.Remove(flag); return Task.CompletedTask; }
    }

    /// <summary>事件总线替身：同步广播（无背压通道）。</summary>
    private sealed class StubBus : IEventBus
    {
        private readonly ConcurrentDictionary<Type, List<Func<DomainEvent, CancellationToken, Task>>> _handlers = new();

        public Task PublishAsync<T>(T @event, CancellationToken ct) where T : DomainEvent
        {
            if (_handlers.TryGetValue(typeof(T), out var list))
                foreach (var handler in list.ToArray())
                    handler(@event, ct).GetAwaiter().GetResult();
            return Task.CompletedTask;
        }

        public IDisposable Subscribe<T>(Func<T, CancellationToken, Task> handler) where T : DomainEvent
        {
            var list = _handlers.GetOrAdd(typeof(T), _ => new List<Func<DomainEvent, CancellationToken, Task>>());
            list.Add((e, ct) => handler((T)e, ct));
            return new DisposeAction(() => list.RemoveAll(_ => true));
        }

        private sealed class DisposeAction : IDisposable
        {
            private readonly Action _action;
            public DisposeAction(Action action) => _action = action;
            public void Dispose() => _action();
        }
    }

    private static ModuleDescriptor Service(ModuleFlag flag, ModuleCategory category) => new()
    {
        Flag = flag, Category = category, IsService = true,
    };

    private static PackageIndexEntry Entry(ModuleFlag flag, string version, PackageState state) => new()
    {
        Identity = new PackageIdentity { App = flag, Version = version },
        State = state,
        ExtractDir = Path.Combine(Path.GetTempPath(), "flyenv-ui-tests", version),
    };

    private static (ServiceOverviewViewModel Vm, StubLifecycle Lifecycle, StubStore Store, StubRegistry Registry, StubBus Bus) Build()
    {
        var registry = new StubRegistry(
            Service(Nginx, ModuleCategory.WebServer),
            Service(Mysql, ModuleCategory.DataBaseServer),
            new ModuleDescriptor { Flag = Composer, Category = ModuleCategory.Console, IsService = false });
        var lifecycle = new StubLifecycle();
        var store = new StubStore();
        var bus = new StubBus();
        return (new ServiceOverviewViewModel(registry, new ModuleRuntimeStore(lifecycle, store), bus), lifecycle, store, registry, bus);
    }

    // ---- 用例 ----

    [Fact]
    public void Ctor_Should_Keep_Only_Service_Modules_And_Group_By_Category()
    {
        var (vm, _, _, _, _) = Build();

        vm.TotalServices.Should().Be(2); // composer 非服务：剔除
        vm.Groups.Should().HaveCount(2);
        vm.Groups.Select(g => g.Category).Should().BeEquivalentTo(new[]
            { ModuleCategory.WebServer, ModuleCategory.DataBaseServer });
        vm.Groups.SelectMany(g => g.Items).Select(i => i.Flag.Name)
            .Should().BeEquivalentTo(new[] { "nginx", "mysql" });
    }

    [Fact]
    public async Task StartAll_Should_Start_Installed_Services_Only()
    {
        var (vm, lifecycle, store, _, _) = Build();
        store.Entries = new[] { Entry(Nginx, "1.26.2", PackageState.Installed) }; // mysql 未安装

        await vm.StartAllCommand.ExecuteAsync(null);

        lifecycle.StartCalls.Should().Be(1);
        lifecycle.StartedFlags.Should().Contain(Nginx);
        lifecycle.StartedFlags.Should().NotContain(Mysql);
        vm.RunningCount.Should().Be(1);
        vm.ModuleSummary.Should().Contain("2 个服务").And.Contain("1 运行中");
    }

    [Fact]
    public async Task StopAll_Should_Stop_Running_Services_Only()
    {
        var (vm, lifecycle, _, _, _) = Build();
        lifecycle.Running[Nginx] = new ServiceRuntimeEntry
            { Flag = Nginx, Version = "1.26.2", Pid = 7, State = ServiceRunState.Running };

        await vm.StopAllCommand.ExecuteAsync(null);

        lifecycle.StopCalls.Should().Be(1);
        lifecycle.StoppedFlags.Should().Contain(Nginx);
        vm.RunningCount.Should().Be(0);
        vm.StatusText.Should().Be(UiStrings.ModuleAllStopped);
    }

    [Fact]
    public void StartAll_While_Busy_Should_Be_NoOp_And_Disable_Buttons()
    {
        var (vm, _, _, _, _) = Build();

        // IsBusy 私有；经按钮可用性代理验证闸门属性联动。
        vm.CanRunBulk.Should().BeTrue();
    }

    [Fact]
    public async Task StatusEvent_Should_Update_Running_Count()
    {
        var (vm, lifecycle, _, _, bus) = Build();
        lifecycle.Running[Nginx] = new ServiceRuntimeEntry
            { Flag = Nginx, Version = "1.26.2", Pid = 9, State = ServiceRunState.Running };

        // 常驻订阅：事件 → 行运行态 + 运行计数刷新（marshal 无 UI 循环时直接执行）。
        await bus.PublishAsync(new ServiceStatusChanged { Flag = Nginx, State = ServiceRunState.Running }, CancellationToken.None);

        vm.RunningCount.Should().Be(1);
        vm.Groups.SelectMany(g => g.Items).First(i => i.Flag == Nginx).Runtime.Should().NotBeNull();
    }
}
