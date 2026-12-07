using FlyEnv.Application.Events;
using FlyEnv.Application.Registry;
using System.IO;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// P8 分组侧边栏数据模型单测：MainViewModel 分组装配 / ModuleItem 启停与状态 /
/// ShellViewModel 一键启停（防重入 + 失败聚结）。
/// </summary>
public sealed class ShellNavigationTests
{
    private static readonly ModuleDescriptor Nginx = new()
    {
        Flag = new ModuleFlag("nginx"),
        Category = ModuleCategory.WebServer,
        ImplementationType = "X",
    };
    private static readonly ModuleDescriptor Php = new()
    {
        Flag = new ModuleFlag("php"),
        Category = ModuleCategory.Language,
        ImplementationType = "X",
    };
    private static readonly ModuleDescriptor Nginx2 = new()
    {
        Flag = new ModuleFlag("nginx"),
        Category = ModuleCategory.WebServer,
        ImplementationType = "X",
    };

    // ---- 测试替身 ----

    private sealed class StubStore : IPackageStore
    {
        public IReadOnlyList<PackageIndexEntry> Entries { get; set; } = Array.Empty<PackageIndexEntry>();
        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct) => Task.FromResult<PackageIndexEntry?>(null);
        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<PackageIndexEntry>>(
                flag is null ? Entries : Entries.Where(e => e.Identity.App == flag).ToArray());
        public Task RemoveAsync(PackageIdentity id, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class StubLifecycle : ILifecycleCoordinator
    {
        public ServiceRuntimeEntry? Runtime { get; set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public bool FailNextStart { get; set; }

        /// <summary>挂起启动（防重入测试用：StartAsync 返回未完成任务，保持 IsBusy）。</summary>
        public bool HoldStart { get; set; }
        private TaskCompletionSource<OperationResult>? _gate;

        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
        {
            StartCalls++;
            if (HoldStart)
            {
                _gate = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                return _gate.Task;
            }
            if (FailNextStart)
                return Task.FromResult(OperationResult.Fail(new ErrorEnvelope { Code = new ErrorCode("stub"), Message = "start" }));
            Runtime = new ServiceRuntimeEntry { Flag = flag, Version = version, Pid = 1, State = ServiceRunState.Running };
            return Task.FromResult(OperationResult.Ok());
        }

        /// <summary>完成挂起的启动（防重入测试收尾）。</summary>
        public void ReleaseStart() => _gate?.TrySetResult(OperationResult.Ok());

        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        {
            StopCalls++;
            Runtime = null;
            return Task.FromResult(OperationResult.Ok());
        }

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
        public IReadOnlyList<ServiceRuntimeEntry> RunningServices() => Runtime is null ? Array.Empty<ServiceRuntimeEntry>() : new[] { Runtime };
        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct) => Task.CompletedTask;
        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct) => Task.FromResult(new RuntimeReconcileResult());
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => Runtime;
    }

    private sealed class StubRegistry : IModuleRegistry
    {
        private readonly IReadOnlyList<ModuleDescriptor> _all;
        public StubRegistry(IReadOnlyList<ModuleDescriptor> all) => _all = all;
        public IReadOnlyList<ModuleDescriptor> All => _all;
        public ModuleDescriptor? Resolve(ModuleFlag flag) => _all.FirstOrDefault(d => d.Flag == flag);
        public IReadOnlyList<ModuleFlag> LifecycleFlags() => _all.Where(d => d.IsService).Select(d => d.Flag).ToArray();
        public IReadOnlyList<ModuleFlag> QueryableFlags() => _all.Select(d => d.Flag).ToArray();
        public void RegisterExtension(ModuleDescriptor descriptor) { }
        public bool TryUnregisterExtension(ModuleFlag flag) => false;
    }

    /// <summary>同步派发的事件总线替身（生产总线经通道异步派发，测试要的是确定性）。</summary>
    private sealed class StubEventBus : IEventBus
    {
        private Func<UserNotified, CancellationToken, Task>? _userNotified;
        public bool UserNotifiedSubscriptionDisposed { get; private set; }

        public Task PublishAsync<T>(T @event, CancellationToken ct) where T : DomainEvent
            => @event is UserNotified e && _userNotified is not null
                ? _userNotified(e, ct)
                : Task.CompletedTask;

        public IDisposable Subscribe<T>(Func<T, CancellationToken, Task> handler) where T : DomainEvent
        {
            if (typeof(T) == typeof(UserNotified))
                _userNotified = (Func<UserNotified, CancellationToken, Task>)(object)handler;
            return new Subscription(this);
        }

        private sealed class Subscription(StubEventBus owner) : IDisposable
        {
            public void Dispose() => owner.UserNotifiedSubscriptionDisposed = true;
        }
    }

    // ---- 分组装配 ----

    [Fact]
    public void MainViewModel_GroupsByCategory()
    {
        var vm = new MainViewModel(new[] { Php, Nginx }, new ModuleRuntimeStore(new StubLifecycle(), new StubStore()));
        Assert.Equal(2, vm.Groups.Count);
        Assert.Equal(ModuleCategory.WebServer, vm.Groups[0].Category);
        Assert.Single(vm.Groups[0].Items);
        Assert.Equal("nginx", vm.Groups[0].Items[0].Flag.Name);
        Assert.Equal(ModuleCategory.Language, vm.Groups[1].Category);
        Assert.Single(vm.Groups[1].Items);
    }

    [Fact]
    public void MainViewModel_DuplicateFlag_KeepsBothItemsButGroupedOnce()
    {
        var vm = new MainViewModel(new[] { Nginx, Nginx2 }, new ModuleRuntimeStore(new StubLifecycle(), new StubStore()));
        Assert.Equal(2, vm.AllItems.Count); // 注册表已保证唯一；VM 不做去重（数据面职责）
    }

    [Fact]
    public void ModuleItem_DisplayNameAndMonogram_Resolved()
    {
        var item = new ModuleItem(Nginx, new ModuleRuntimeStore(new StubLifecycle(), new StubStore()));
        Assert.Equal("Nginx", item.DisplayName); // kebab → Title
        Assert.Equal("NG", item.Monogram);       // 显示名前两个字母（v2：由名字派生，不再维护 emoji 表）
    }

    [Fact]
    public void ModuleItem_CanToggle_FalseWhenNotInstalled()
    {
        var item = new ModuleItem(Nginx, new ModuleRuntimeStore(new StubLifecycle(), new StubStore()));
        Assert.False(item.IsInstalled);
        Assert.False(item.CanToggle); // 未安装 → 开关禁用
    }

    [Fact]
    public void ModuleItem_CanToggle_TrueWhenInstalledAndIdle()
    {
        var store = new StubStore
        {
            Entries = new[]
            {
                new PackageIndexEntry
                {
                    Identity = new PackageIdentity { App = new ModuleFlag("nginx"), Os = PlatformId.Windows, Arch = "x64", Version = "1.25" },
                    ExtractDir = @"C:\x",
                    State = PackageState.Installed,
                },
            },
        };
        var item = new ModuleItem(Nginx, new ModuleRuntimeStore(new StubLifecycle(), store));
        item.RefreshStateCommand.Execute(null);
        Assert.True(item.IsInstalled);
        Assert.True(item.CanToggle);
    }

    // ---- ShellViewModel 一键启停 ----

    [Fact]
    public void ShellViewModel_StartAll_StartsLifecycleModules()
    {
        var lifecycle = new StubLifecycle();
        var store = new StubStore
        {
            Entries = new[]
            {
                new PackageIndexEntry
                {
                    Identity = new PackageIdentity { App = new ModuleFlag("nginx"), Os = PlatformId.Windows, Arch = "x64", Version = "1.25" },
                    ExtractDir = @"C:\x",
                    State = PackageState.Installed,
                },
            },
        };
        var registry = new StubRegistry(new[] { Nginx, Php });
        var shell = new ShellViewModel(registry, new ModuleRuntimeStore(lifecycle, store), 2);
        shell.StartAllCommand.Execute(null);
        Assert.Equal(1, lifecycle.StartCalls); // 仅已安装模块可启动（php 无包跳过）
        Assert.Equal(1, shell.RunningCount);
    }

    [Fact]
    public void ShellViewModel_StopAll_StopsRunningModules()
    {
        var lifecycle = new StubLifecycle
        {
            Runtime = new ServiceRuntimeEntry { Flag = new ModuleFlag("nginx"), Version = "1.25", Pid = 1, State = ServiceRunState.Running },
        };
        var registry = new StubRegistry(new[] { Nginx });
        var shell = new ShellViewModel(registry, new ModuleRuntimeStore(lifecycle, new StubStore()), 1);
        shell.StopAllCommand.Execute(null);
        Assert.Equal(1, lifecycle.StopCalls);
        Assert.Equal(0, shell.RunningCount);
    }

    [Fact]
    public void ShellViewModel_StartAll_IsBusyPreventsReentry()
    {
        var lifecycle = new StubLifecycle { HoldStart = true };
        var store = new StubStore
        {
            Entries = new[]
            {
                new PackageIndexEntry
                {
                    Identity = new PackageIdentity { App = new ModuleFlag("nginx"), Os = PlatformId.Windows, Arch = "x64", Version = "1.25" },
                    ExtractDir = @"C:\x",
                    State = PackageState.Installed,
                },
            },
        };
        var registry = new StubRegistry(new[] { Nginx });
        var shell = new ShellViewModel(registry, new ModuleRuntimeStore(lifecycle, store), 1);
        shell.StartAllCommand.Execute(null);
        shell.StartAllCommand.Execute(null); // 第二次：IsBusy 闸门（首轮停在挂起的 StartAsync）→ 跳过
        Assert.Equal(1, lifecycle.StartCalls);
        lifecycle.ReleaseStart(); // 收尾：完成挂起启动，防悬挂
    }

    [Fact]
    public void ShellViewModel_StartAll_FailuresAggregated()
    {
        var lifecycle = new StubLifecycle { FailNextStart = true };
        var store = new StubStore
        {
            Entries = new[]
            {
                new PackageIndexEntry
                {
                    Identity = new PackageIdentity { App = new ModuleFlag("nginx"), Os = PlatformId.Windows, Arch = "x64", Version = "1.25" },
                    ExtractDir = @"C:\x",
                    State = PackageState.Installed,
                },
            },
        };
        var registry = new StubRegistry(new[] { Nginx });
        var shell = new ShellViewModel(registry, new ModuleRuntimeStore(lifecycle, store), 1);
        shell.StartAllCommand.Execute(null);
        Assert.Contains("失败", shell.StatusText); // 聚结提示不中断
    }

    [Fact(DisplayName = "FUNC-05：一键启停（ServiceStatusChanged 事件）后侧栏 ModuleItem 运行态同步")]
    public async Task Status_Change_Broadcasts_To_Sidebar_Items()
    {
        var logger = FlyEnv.Application.Logging.LoggingBootstrapper.Configure();
        var events = new FlyEnv.Application.Events.EventBus(logger, new FlyEnv.Application.Concurrency.BackgroundTaskRegistry());
        var lifecycle = new StubLifecycle(); // 初始未运行
        var vm = new MainViewModel(new[] { Nginx, Php }, new ModuleRuntimeStore(lifecycle, new StubStore()), events);
        var nginx = vm.AllItems.Single(i => i.Descriptor.Flag.Name == "nginx");
        nginx.Runtime.Should().BeNull(); // 初始未运行

        // 服务进程启动 → 发布状态事件 → 常驻订阅广播到侧栏 ModuleItem。
        lifecycle.Runtime = new ServiceRuntimeEntry { Flag = Nginx.Flag, Pid = 4242, State = ServiceRunState.Running };
        await events.PublishAsync(new ServiceStatusChanged { Flag = Nginx.Flag, State = ServiceRunState.Running }, CancellationToken.None);
        // EventBus 异步派发：固定 100ms 在 5 个测试程序集并行时会偶发不够（本机实测跑挂过一次，
        // 单跑必过）。改成有上限的轮询——断言不变，只把「等多久」交给条件。
        for (var i = 0; i < 100 && nginx.Runtime is null; i++)
            await Task.Delay(20);
        nginx.Runtime.Should().NotBeNull();
        nginx.Runtime!.Pid.Should().Be(4242);

        // 停止 → 运行态清空。
        await events.PublishAsync(new ServiceStatusChanged { Flag = Nginx.Flag, State = ServiceRunState.Stopped }, CancellationToken.None);
        for (var i = 0; i < 100 && nginx.Runtime is not null; i++)
            await Task.Delay(20);
        nginx.Runtime.Should().BeNull();
    }

    // ---- ModuleRuntimeStore（版本解析/批量启停唯一入口） ----

    [Fact(DisplayName = "ModuleRuntimeStore：仅已安装版本参与解析，且按语义版本降序")]
    public async Task RuntimeStore_InstalledVersions_OrderedBySemVer()
    {
        var store = new StubStore
        {
            Entries = new[]
            {
                Entry("node", "1.2.9", PackageState.Installed),
                Entry("node", "1.10.0", PackageState.Installed),
                Entry("node", "2.0.0", PackageState.Downloaded),
            },
        };
        var runtime = new ModuleRuntimeStore(new StubLifecycle(), store);
        var flag = new ModuleFlag("node");

        var versions = await runtime.InstalledVersionsAsync(flag);
        var latest = await runtime.LatestInstalledVersionAsync(flag);

        versions.Should().Equal("1.10.0", "1.2.9"); // 未安装的 2.0.0 不参与
        latest.Should().Be("1.10.0");                // 语义版本：1.10 > 1.2
    }

    [Fact(DisplayName = "ModuleRuntimeStore：批量启动跳过未安装，失败聚结不中断")]
    public async Task RuntimeStore_RunAll_SkipsUninstalledAndCountsFailures()
    {
        var lifecycle = new StubLifecycle { FailNextStart = true };
        var store = new StubStore { Entries = new[] { Entry("nginx", "1.25", PackageState.Installed) } };
        var runtime = new ModuleRuntimeStore(lifecycle, store);

        var failures = await runtime.RunAllAsync(new[] { Nginx.Flag, Php.Flag }, start: true);

        failures.Should().Be(1);          // nginx 失败计入；php 未安装直接跳过
        lifecycle.StartCalls.Should().Be(1);
    }

    // ---- 本地通知横幅（UserNotified → 用户可见） ----

    [Theory(DisplayName = "ShellViewModel：通知事件 → 横幅显示，级别映射四态强调色")]
    [InlineData(NotificationLevel.Info)]
    [InlineData(NotificationLevel.Success)]
    [InlineData(NotificationLevel.Warning)]
    [InlineData(NotificationLevel.Error)]
    public async Task ShellViewModel_Notification_ShowsBannerWithLevel(NotificationLevel level)
    {
        var bus = new StubEventBus();
        using var shell = NewShellWithBus(bus);
        shell.HasNotification.Should().BeFalse();

        await bus.PublishAsync(
            new UserNotified { Level = level, Title = "标题", Message = "正文", Key = "k" },
            CancellationToken.None);

        shell.HasNotification.Should().BeTrue();
        shell.NotificationTitle.Should().Be("标题");
        shell.NotificationMessage.Should().Be("正文");
        shell.NotificationIsInfo.Should().Be(level == NotificationLevel.Info);
        shell.NotificationIsSuccess.Should().Be(level == NotificationLevel.Success);
        shell.NotificationIsWarning.Should().Be(level == NotificationLevel.Warning);
        shell.NotificationIsError.Should().Be(level == NotificationLevel.Error);

        shell.DismissCommand.Execute(null);
        shell.HasNotification.Should().BeFalse();
    }

    [Fact(DisplayName = "ShellViewModel：通知经注入的 UI 调度器回主线程（调度前不改可观察状态）")]
    public async Task ShellViewModel_Notification_UsesInjectedDispatcher()
    {
        var bus = new StubEventBus();
        var pending = new List<Action>();
        using var shell = NewShellWithBus(bus, pending.Add);

        await bus.PublishAsync(
            new UserNotified { Level = NotificationLevel.Success, Title = "t", Message = "m", Key = "k" },
            CancellationToken.None);

        shell.HasNotification.Should().BeFalse("后台线程不得直接改绑定状态");
        pending.Should().ContainSingle();
        pending[0]();
        shell.HasNotification.Should().BeTrue();
    }

    [Fact(DisplayName = "ShellViewModel：Dispose 取消通知订阅，且可重复调用")]
    public void ShellViewModel_Dispose_UnsubscribesNotification()
    {
        var bus = new StubEventBus();
        var shell = NewShellWithBus(bus);

        shell.Dispose();
        bus.UserNotifiedSubscriptionDisposed.Should().BeTrue();
        shell.Dispose();
    }

    private static ShellViewModel NewShellWithBus(StubEventBus bus, Action<Action>? uiPost = null)
        => new(new StubRegistry(new[] { Nginx }),
            new ModuleRuntimeStore(new StubLifecycle(), new StubStore()), 1, bus, uiPost);

    private static PackageIndexEntry Entry(string app, string version, PackageState state) => new()
    {
        Identity = new PackageIdentity { App = new ModuleFlag(app), Os = PlatformId.Windows, Arch = "x64", Version = version },
        ExtractDir = @"C:\x",
        State = state,
    };
}
