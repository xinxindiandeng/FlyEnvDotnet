using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 侧边栏激活态回归测试：**任何时刻最多一行带激活标记**。
/// <para>
/// 背景：v2 初版让模块行转发 <c>ModuleItem.IsSelected</c>、全局行用导航 Id，形成双源。
/// 结果是"启动组"与上次停留的模块同时高亮（折叠态像素扫描实测到两条 3px 竖条：
/// y=275 与 y=569）—— 界面在回答"我在哪"时给了两个答案。
/// 这类缺陷单元测试比截图更早、更稳地拦住，故在此钉死。
/// </para>
/// </summary>
public sealed class SidebarActiveStateTests
{
    private static readonly ModuleDescriptor Git = new()
    {
        Flag = new ModuleFlag("git"),
        Category = ModuleCategory.WebServer,
        ImplementationType = "X",
    };

    private static readonly ModuleDescriptor Php = new()
    {
        Flag = new ModuleFlag("php"),
        Category = ModuleCategory.Language,
        ImplementationType = "X",
    };

    [Fact]
    public void ActiveRows_AtMostOne_AcrossPageSwitches()
    {
        var vm = NewSidebar(out var main);

        // 默认选中第一个模块（MainViewModel 构造即 SelectModule），但当时停在全局页。
        vm.SetActive("global:startup-group");
        Assert.Single(ActiveRows(vm));

        foreach (var pageId in new[] { "module:git", "global:settings", "module:php", "global:diagnostics" })
        {
            vm.SetActive(pageId);
            var active = ActiveRows(vm);
            Assert.True(active.Count == 1, $"{pageId} 之后激活行数={active.Count}（应为 1）：{string.Join(",", active.Select(r => r.Title))}");
        }
    }

    [Fact]
    public void ModuleRow_FollowsNavigation_NotModuleSelection()
    {
        var vm = NewSidebar(out var main);
        var git = main.AllItems.Single(i => i.Flag.Name == "git");

        // 用户点了 git：模块页展示它（IsSelected=true），导航也在 module:git。
        main.SelectModule(git);
        vm.SetActive("module:git");
        Assert.True(RowOf(vm, "git").IsRowActive);

        // 用户又去了设置页：模块的 IsSelected 仍是 true（模块页仍记得自己是谁），
        // 但侧边栏不该再宣称"你在这里"——否则折叠态下会出现两条激活竖条。
        vm.SetActive("global:settings");
        Assert.True(git.IsSelected);
        Assert.False(RowOf(vm, "git").IsRowActive);
        Assert.True(RowOf(vm, "global:settings").IsRowActive);
    }

    [Fact]
    public void Rebuild_PreservesActiveRow()
    {
        var vm = NewSidebar(out _);
        vm.SetActive("module:php");

        // 搜索/折叠/数据重载都会 Rebuild 行；重建后激活态必须还在（否则行一重建高亮就丢）。
        vm.FilterText = "ph";
        Assert.True(RowOf(vm, "php").IsRowActive);

        vm.FilterText = string.Empty;
        vm.IsExpanded = false;
        Assert.True(RowOf(vm, "php").IsRowActive);
    }

    [Fact]
    public void FoldedState_MovesRunDotIntoIconTile_SoLayoutDoesNotShift()
    {
        // 折叠时行宽只有 48px：底块 24 + 行尾点 14 + 内边距 14 = 52，会溢出并让居中的图标偏右。
        // 故折叠态必须把状态点换成"叠在底块角上、不占宽度"的那个。
        var descriptors = new[] { Git, Php };
        var lifecycle = new StubLifecycle
        {
            Runtime = new ServiceRuntimeEntry { Flag = Git.Flag, Version = "1.0", Pid = 1, State = ServiceRunState.Running },
        };
        var main = new MainViewModel(descriptors, new ModuleRuntimeStore(lifecycle, new StubStore()));
        var shell = new ShellViewModel(new StubRegistry(descriptors), new ModuleRuntimeStore(lifecycle, new StubStore()), descriptors.Length);
        var vm = new SidebarViewModel(main, shell, GlobalPages(), _ => { });

        var expanded = ModuleRow(vm, "git");
        Assert.True(expanded.IsRunning);
        Assert.True(expanded.ShowRunDot);          // 展开：行尾点，占 Auto 列
        Assert.False(expanded.ShowRunDotFolded);

        vm.IsExpanded = false;                     // Rebuild 会重建行，需重新取
        var folded = ModuleRow(vm, "git");
        Assert.True(folded.IsRunning);
        Assert.False(folded.ShowRunDot);           // 折叠：行尾点关闭（这正是挤偏图标的那个）
        Assert.True(folded.ShowRunDotFolded);      // 改用叠在底块角上的点
    }

    private static SidebarRow ModuleRow(SidebarViewModel vm, string flag)
        => vm.Rows.Single(r => r.Kind == SidebarRowKind.Module && r.Module!.Flag.Name == flag);

    private static SidebarViewModel NewSidebar(out MainViewModel main)
    {
        var descriptors = new[] { Git, Php };
        main = new MainViewModel(descriptors, new ModuleRuntimeStore(new StubLifecycle(), new StubStore()));
        var shell = new ShellViewModel(new StubRegistry(descriptors), new ModuleRuntimeStore(new StubLifecycle(), new StubStore()), descriptors.Length);
        return new SidebarViewModel(main, shell, GlobalPages(), _ => { });
    }

    private static IReadOnlyList<PageDescriptor> GlobalPages() => new[]
    {
        Page("global:startup-group", "Startup"),
        Page("global:settings", "Settings"),
        Page("global:diagnostics", "Diagnostics"),
    };

    private static PageDescriptor Page(string id, string title) => new()
    {
        Id = id,
        Title = title,
        Group = "global",
        Factory = static () => throw new NotSupportedException("测试不实例化页面"),
    };

    private static SidebarRow RowOf(SidebarViewModel vm, string key)
        => vm.Rows.First(r => r.Kind == SidebarRowKind.Module
            ? r.Module!.Flag.Name == key
            : r.PageId == (key.StartsWith("global:", StringComparison.Ordinal) ? key : "global:" + key));

    private static List<SidebarRow> ActiveRows(SidebarViewModel vm) => vm.Rows.Where(r => r.IsRowActive).ToList();

    // ---- 测试替身 ----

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

    private sealed class StubStore : IPackageStore
    {
        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct) => Task.FromResult<PackageIndexEntry?>(null);
        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<PackageIndexEntry>>(Array.Empty<PackageIndexEntry>());
        public Task RemoveAsync(PackageIdentity id, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class StubLifecycle : ILifecycleCoordinator
    {
        public ServiceRuntimeEntry? Runtime { get; set; }
        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
        {
            Runtime = new ServiceRuntimeEntry { Flag = flag, Version = version, Pid = 1 };
            return Task.FromResult(OperationResult.Ok());
        }
        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        {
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
}
