using FlyEnv.Application.Events;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 主视图模型的「重建」与「状态广播」：这两条是侧边栏正确性的关键，
/// 而它们都发生在**运行期**（自定义模块增删、后台服务启停），启动时一次性装配覆盖不到。
/// 具体约束：
/// ① Reload 必须复用未变模块的实例 —— 否则用户刚设的显隐/选中会被重置；
/// ② 选中项被删除必须回退，否则内容区会停在已删页面；
/// ③ 状态事件必须落到对应 ModuleItem，且 Dispose 后不再响应（防窗口关闭后回调已释放对象）。
/// </summary>
public sealed class MainViewModelReloadTests
{
    private static ModuleDescriptor Module(string flag, string? displayName = null, int order = int.MaxValue) => new()
    {
        Flag = new ModuleFlag(flag),
        Category = ModuleCategory.WebServer,
        ImplementationType = "X",
        DisplayName = displayName ?? string.Empty,
        Order = order,
    };

    private static (MainViewModel Vm, StubLifecycle Lifecycle, StubEventBus Bus) NewVm(params ModuleDescriptor[] descriptors)
    {
        var lifecycle = new StubLifecycle();
        var bus = new StubEventBus();
        var vm = new MainViewModel(descriptors, new ModuleRuntimeStore(lifecycle, new StubStore()), bus);
        return (vm, lifecycle, bus);
    }

    [Fact(DisplayName = "重建：描述符未变 → 复用原 ModuleItem（显隐设置不被重置）")]
    public void Reload_UnchangedDescriptor_ReusesInstance()
    {
        var nginx = Module("nginx");
        var (vm, _, _) = NewVm(nginx);
        var before = vm.AllItems.Single();
        before.IsSidebarVisible = false; // 用户隐藏了 nginx

        vm.Reload(new[] { nginx });

        vm.AllItems.Single().Should().BeSameAs(before);
        vm.AllItems.Single().IsSidebarVisible.Should().BeFalse("重建不能把用户的显隐设置抹掉");
    }

    [Fact(DisplayName = "重建：描述符变化（显示名改）→ 重建该模块项")]
    public void Reload_ChangedDescriptor_Rebuilds()
    {
        var (vm, _, _) = NewVm(Module("nginx", "Nginx"));
        var before = vm.AllItems.Single();

        vm.Reload(new[] { Module("nginx", "Nginx Plus") });

        vm.AllItems.Single().Should().NotBeSameAs(before);
        vm.AllItems.Single().DisplayName.Should().Be("Nginx Plus");
    }

    [Fact(DisplayName = "重建：选中项被删除 → 回退到首个模块（内容区不停在已删页）")]
    public void Reload_SelectedRemoved_FallsBackToFirst()
    {
        var (vm, _, _) = NewVm(Module("nginx"), Module("caddy"));
        vm.SelectModule(vm.AllItems.Single(i => i.Flag.Name == "caddy"));

        vm.Reload(new[] { Module("nginx") });

        vm.SelectedModule.Should().NotBeNull();
        vm.SelectedModule!.Flag.Name.Should().Be("nginx");
        vm.AllItems.Single().IsSelected.Should().BeTrue();
    }

    [Fact(DisplayName = "重建：新增模块 → 出现在集合里，且触发 Reloaded（侧栏控件要据此重建）")]
    public void Reload_AddedModule_RaisesReloaded()
    {
        var (vm, _, _) = NewVm(Module("nginx"));
        var raised = 0;
        vm.Reloaded += () => raised++;

        vm.Reload(new[] { Module("nginx"), Module("caddy") });

        vm.AllItems.Select(i => i.Flag.Name).Should().BeEquivalentTo(new[] { "nginx", "caddy" });
        raised.Should().Be(1);
    }

    [Fact(DisplayName = "重建：显式 Order 生效（同分类内按 Order 排，未声明排末尾）")]
    public void Reload_OrdersByExplicitOrder()
    {
        var (vm, _, _) = NewVm(Module("nginx", order: 2));

        vm.Reload(new[] { Module("nginx", order: 2), Module("caddy", order: 1), Module("apache") });

        vm.AllItems.Select(i => i.Flag.Name).Should().Equal("caddy", "nginx", "apache");
    }

    [Fact(DisplayName = "状态广播：Running 事件 → 对应模块项运行态来自协调器")]
    public async Task StatusEvent_Running_UpdatesRuntime()
    {
        var (vm, lifecycle, bus) = NewVm(Module("nginx"));
        lifecycle.Runtime = new ServiceRuntimeEntry
        {
            Flag = new ModuleFlag("nginx"),
            Version = "1.27.0",
            Pid = 4242,
            State = ServiceRunState.Running,
        };

        await bus.PublishAsync(new ServiceStatusChanged
        {
            Flag = new ModuleFlag("nginx"),
            State = ServiceRunState.Running,
        }, CancellationToken.None);

        vm.AllItems.Single().Runtime.Should().NotBeNull();
        vm.AllItems.Single().Runtime!.Pid.Should().Be(4242);
    }

    [Fact(DisplayName = "状态广播：Stopped 事件 → 运行态清空（不查协调器，避免残留）")]
    public async Task StatusEvent_Stopped_ClearsRuntime()
    {
        var (vm, lifecycle, bus) = NewVm(Module("nginx"));
        lifecycle.Runtime = new ServiceRuntimeEntry
        {
            Flag = new ModuleFlag("nginx"),
            Version = "1.27.0",
            Pid = 4242,
            State = ServiceRunState.Running,
        };
        await bus.PublishAsync(new ServiceStatusChanged
        {
            Flag = new ModuleFlag("nginx"),
            State = ServiceRunState.Running,
        }, CancellationToken.None);

        await bus.PublishAsync(new ServiceStatusChanged
        {
            Flag = new ModuleFlag("nginx"),
            State = ServiceRunState.Stopped,
        }, CancellationToken.None);

        vm.AllItems.Single().Runtime.Should().BeNull();
    }

    [Fact(DisplayName = "状态广播：Dispose 后不再响应（窗口已关闭，回调不能碰已释放对象）")]
    public async Task Dispose_StopsListening()
    {
        var (vm, lifecycle, bus) = NewVm(Module("nginx"));
        lifecycle.Runtime = new ServiceRuntimeEntry
        {
            Flag = new ModuleFlag("nginx"),
            Version = "1.27.0",
            Pid = 4242,
            State = ServiceRunState.Running,
        };

        vm.Dispose();
        await bus.PublishAsync(new ServiceStatusChanged
        {
            Flag = new ModuleFlag("nginx"),
            State = ServiceRunState.Running,
        }, CancellationToken.None);

        vm.AllItems.Single().Runtime.Should().BeNull();
    }

    // ---- 测试替身 ----

    // 同步派发的事件总线：真总线走后台通道，断言会赛跑。
    // 这里只验证「收到事件后怎么处理」，通道语义由 Application 层自己的测试负责。
    private sealed class StubEventBus : IEventBus
    {
        private readonly List<object> _handlers = new();

        public Task PublishAsync<T>(T @event, CancellationToken ct) where T : DomainEvent
        {
            foreach (var h in _handlers.OfType<Func<T, CancellationToken, Task>>().ToArray())
                h(@event, ct);
            return Task.CompletedTask;
        }

        public IDisposable Subscribe<T>(Func<T, CancellationToken, Task> handler) where T : DomainEvent
        {
            _handlers.Add(handler);
            return new Unsubscriber(_handlers, handler);
        }

        private sealed class Unsubscriber : IDisposable
        {
            private readonly List<object> _handlers;
            private readonly object _handler;
            public Unsubscriber(List<object> handlers, object handler)
            {
                _handlers = handlers;
                _handler = handler;
            }
            public void Dispose() => _handlers.Remove(_handler);
        }
    }

    private sealed class StubStore : IPackageStore
    {
        public IReadOnlyList<PackageIndexEntry> Entries { get; set; } = Array.Empty<PackageIndexEntry>();
        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct)
            => Task.FromResult<PackageIndexEntry?>(null);
        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<PackageIndexEntry>>(Array.Empty<PackageIndexEntry>());
        public Task RemoveAsync(PackageIdentity id, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class StubLifecycle : ILifecycleCoordinator
    {
        public ServiceRuntimeEntry? Runtime { get; set; }

        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> RestartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> SwitchVersionAsync(ModuleFlag flag, string newVersion, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> PauseAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> ResumeAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        public bool IsBusy(ModuleFlag flag) => false;
        public IReadOnlyList<OperationSnapshot> ActiveOperations() => Array.Empty<OperationSnapshot>();
        public IReadOnlyList<ServiceRuntimeEntry> RunningServices()
            => Runtime is null ? Array.Empty<ServiceRuntimeEntry>() : new[] { Runtime };
        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct) => Task.CompletedTask;
        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct) => Task.FromResult(new RuntimeReconcileResult());
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => Runtime?.Flag == flag ? Runtime : null;
    }
}
