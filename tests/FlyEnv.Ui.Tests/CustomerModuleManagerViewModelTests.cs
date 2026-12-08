using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Execution;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.ViewModels;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 自定义模块管理页 VM：新建/编辑/删除 → 落盘 + 注册表/页面/侧栏即时生效。
/// 覆盖"图形化编辑器"的核心行为（不含 XAML）：校验、标识冲突、改名后旧注册清理、删除二次确认。
/// </summary>
public sealed class CustomerModuleManagerViewModelTests
{
    // ---- 测试替身 ----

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
        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => Task.FromResult(OperationResult.Ok());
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
        public IReadOnlyList<ServiceRuntimeEntry> RunningServices() => Array.Empty<ServiceRuntimeEntry>();
        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct) => Task.CompletedTask;
        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct) => Task.FromResult(new RuntimeReconcileResult());
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => null;
    }

    private sealed class NoopExecutor : ICommandExecutor
    {
        public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new CommandResult());

        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct) => Task.FromResult(1);

        public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;

        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();

        public bool IsProcessAlive(int pid) => true;

        public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeElevation : IElevationService
    {
        public ElevationStatus Status { get; init; } = ElevationStatus.NotElevated;
        public int RestartCount { get; private set; }

        public Task<ElevatedRunResult> RunElevatedAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new ElevatedRunResult());

        public Task<ElevatedRunResult> SpawnElevatedAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new ElevatedRunResult());

        public bool TryRestartElevated()
        {
            RestartCount++;
            return true;
        }
    }

    private sealed record Harness(
        CustomerModuleManagerViewModel Vm,
        ModuleCatalog Registry,
        PageRegistry Pages,
        MainViewModel Sidebar,
        string Path) : IDisposable
    {
        /// <summary>
        /// 删除本用例独占的临时目录。
        /// 以前 Create 建了目录却没人删：跑几十轮后 %TEMP% 里攒了 400+ 个 flyenv-custmgr-*（实测）。
        /// 删失败不抛：残留无害，但不能掩盖真正的断言失败。
        /// </summary>
        public void Dispose()
        {
            var dir = System.IO.Path.GetDirectoryName(Path);
            try
            {
                if (dir is not null && System.IO.Directory.Exists(dir))
                    System.IO.Directory.Delete(dir, recursive: true);
            }
            catch (System.IO.IOException)
            {
                // 句柄晚释放：留给下次系统清理。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }

    private static Harness Create(params CustomerModuleDefinition[] initial)
        => CreateWith(runtime: null, exitAfterRestart: null, initial);

    private static Harness CreateWith(
        CustomerModuleRuntime? runtime, Action? exitAfterRestart, params CustomerModuleDefinition[] initial)
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "flyenv-custmgr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, CustomerModuleStore.FileName);

        var official = new ModuleDescriptor
        {
            Flag = new ModuleFlag("nginx"),
            Category = ModuleCategory.WebServer,
            ImplementationType = "Nginx",
            DisplayName = "Nginx",
        };
        var registry = new ModuleCatalog(new[] { official });
        foreach (var module in initial)
        {
            try
            {
                registry.RegisterExtension(module.ToDescriptor());
            }
            catch (DomainException)
            {
                // 与内置模块同名：与启动期 CustomerModuleCatalog.RegisterInto 的行为一致（跳过）。
            }
        }

        var pages = new PageRegistry();
        var sidebar = new MainViewModel(registry.All, new ModuleRuntimeStore(new StubLifecycle(), new StubStore()));
        var vm = new CustomerModuleManagerViewModel(
            path, registry, pages, sidebar, runtime, initial, exitAfterRestart);
        return new Harness(vm, registry, pages, sidebar, path);
    }

    private static CustomerModuleDefinition Existing(string id = "my-tools", string label = "我的工具") => new()
    {
        Id = id,
        Label = label,
        Items = new[]
        {
            new CustomerModuleExecItemDefinition { Id = "hello", Name = "打招呼", Command = "echo hi" },
        },
    };

    // ---- 新建 ----

    [Fact]
    public void New_then_save_persists_and_applies_immediately()
    {
        using var h = Create();

        h.Vm.NewCommand.Execute(null);
        h.Vm.EditId = "my-tools";
        h.Vm.EditLabel = "我的工具";
        h.Vm.EditItems[0].Id = "hello";
        h.Vm.EditItems[0].Name = "打招呼";
        h.Vm.EditItems[0].Command = "echo hi";
        h.Vm.SaveCommand.Execute(null);

        // 磁盘
        var loaded = CustomerModuleStore.Load(h.Path);
        loaded.Modules.Should().ContainSingle().Which.Id.Should().Be("my-tools");
        loaded.Modules[0].Items.Should().ContainSingle().Which.Command.Should().Be("echo hi");

        // 注册表 / 页面 / 侧栏（三者必须同一步到位，否则用户会看到"存了但没出现"）
        var descriptor = h.Registry.Resolve(new ModuleFlag("my-tools"));
        descriptor.Should().NotBeNull();
        descriptor!.IsCustomer.Should().BeTrue();
        descriptor.DisplayName.Should().Be("我的工具");
        h.Pages.Find("module:my-tools").Should().NotBeNull();
        h.Sidebar.AllItems.Should().Contain(i => i.Flag.Name == "my-tools");

        h.Vm.IsEditorOpen.Should().BeFalse();
        h.Vm.Modules.Should().ContainSingle();
        h.Vm.HasModules.Should().BeTrue();
        h.Vm.Status.Should().Contain("我的工具");
    }

    [Fact]
    public void Save_invalid_id_reports_and_writes_nothing()
    {
        using var h = Create();

        h.Vm.NewCommand.Execute(null);
        h.Vm.EditId = "../evil";
        h.Vm.EditLabel = "坏模块";
        h.Vm.EditItems[0].Id = "hello";
        h.Vm.EditItems[0].Command = "echo hi";
        h.Vm.SaveCommand.Execute(null);

        File.Exists(h.Path).Should().BeFalse();
        h.Registry.Resolve(new ModuleFlag("../evil")).Should().BeNull();
        h.Vm.IsEditorOpen.Should().BeTrue(); // 校验失败不清空编辑区
        h.Vm.Status.Should().Contain(UiStrings.CustomerIssueId);
    }

    [Fact]
    public void Save_empty_label_reports_and_writes_nothing()
    {
        using var h = Create();

        h.Vm.NewCommand.Execute(null);
        h.Vm.EditId = "my-tools";
        h.Vm.EditLabel = "   ";
        h.Vm.EditItems[0].Id = "hello";
        h.Vm.EditItems[0].Command = "echo hi";
        h.Vm.SaveCommand.Execute(null);

        File.Exists(h.Path).Should().BeFalse();
        h.Vm.Status.Should().Contain(UiStrings.CustomerIssueLabel);
    }

    [Fact]
    public void Save_duplicate_id_reports_conflict()
    {
        using var h = Create(Existing());

        h.Vm.NewCommand.Execute(null);
        h.Vm.EditId = "my-tools";
        h.Vm.EditLabel = "另一个";
        h.Vm.EditItems[0].Id = "hello";
        h.Vm.EditItems[0].Command = "echo hi";
        h.Vm.SaveCommand.Execute(null);

        File.Exists(h.Path).Should().BeFalse();
        h.Vm.Status.Should().Contain("my-tools");
        h.Registry.Resolve(new ModuleFlag("my-tools")).Should().NotBeNull();
    }

    // ---- 编辑 ----

    [Fact]
    public void Edit_rename_replaces_registration_and_page()
    {
        using var h = Create(Existing());
        h.Vm.SelectedModule!.Id.Should().Be("my-tools");

        h.Vm.EditCommand.Execute(null);
        h.Vm.EditId = "my-tools-v2";
        h.Vm.SaveCommand.Execute(null);

        h.Registry.Resolve(new ModuleFlag("my-tools")).Should().BeNull();
        h.Registry.Resolve(new ModuleFlag("my-tools-v2")).Should().NotBeNull();
        h.Pages.Find("module:my-tools").Should().BeNull();
        h.Pages.Find("module:my-tools-v2").Should().NotBeNull();

        var loaded = CustomerModuleStore.Load(h.Path);
        loaded.Modules.Should().ContainSingle().Which.Id.Should().Be("my-tools-v2");
        h.Sidebar.AllItems.Should().NotContain(i => i.Flag.Name == "my-tools");
        h.Sidebar.AllItems.Should().Contain(i => i.Flag.Name == "my-tools-v2");
    }

    [Fact]
    public void Edit_label_updates_sidebar_display_name()
    {
        using var h = Create(Existing(label: "旧名字"));

        h.Vm.EditCommand.Execute(null);
        h.Vm.EditLabel = "新名字";
        h.Vm.SaveCommand.Execute(null);

        var item = h.Sidebar.AllItems.Single(i => i.Flag.Name == "my-tools");
        item.DisplayName.Should().Be("新名字");
    }

    [Fact]
    public void Edit_paths_round_trip_through_text_fields()
    {
        using var h = Create(Existing());

        h.Vm.EditCommand.Execute(null);
        h.Vm.EditConfigPaths = "主配置|C:\\app\\a.conf" + System.Environment.NewLine + "C:\\app\\b.conf";
        h.Vm.EditLogPaths = "日志|C:\\app\\a.log";
        h.Vm.SaveCommand.Execute(null);

        var module = CustomerModuleStore.Load(h.Path).Modules.Single();
        module.ConfigPaths.Should().HaveCount(2);
        module.ConfigPaths[0].Name.Should().Be("主配置");
        module.ConfigPaths[0].Path.Should().Be("C:\\app\\a.conf");
        module.ConfigPaths[1].Name.Should().BeEmpty();
        module.ConfigPaths[1].Path.Should().Be("C:\\app\\b.conf");
        module.LogPaths.Should().ContainSingle().Which.Name.Should().Be("日志");
    }

    [Fact]
    public void Edit_custom_module_shadowed_by_official_id_is_rejected()
    {
        // 手工 JSON 里写了与内置模块同名的条目：启动注册被跳过，但目录里仍能编辑到它。
        using var h = Create(Existing("nginx", "假 Nginx"));

        h.Vm.EditCommand.Execute(null);
        h.Vm.EditLabel = "改名";
        h.Vm.SaveCommand.Execute(null);

        // 不能因为"就是这一条"而放行——注册必失败，重启后仍会被跳过。
        h.Vm.Status.Should().Contain("nginx");
        h.Registry.Resolve(new ModuleFlag("nginx"))!.IsCustomer.Should().BeFalse();
        File.Exists(h.Path).Should().BeFalse();
    }

    [Fact]
    public void Edit_preserves_item_level_paths_when_saving_other_fields()
    {
        var module = new CustomerModuleDefinition
        {
            Id = "my-tools",
            Label = "我的工具",
            Items = new[]
            {
                new CustomerModuleExecItemDefinition
                {
                    Id = "hello",
                    Name = "打招呼",
                    Command = "echo hi",
                    ConfigPaths = new[] { new CustomerPathEntry { Name = "item-conf", Path = "C:\\i.conf" } },
                    LogPaths = new[] { new CustomerPathEntry { Path = "C:\\i.log" } },
                },
            },
        };
        using var h = Create(module);

        h.Vm.EditCommand.Execute(null);
        h.Vm.EditLabel = "改名"; // 只改模块显示名
        h.Vm.SaveCommand.Execute(null);

        // 回归保护：编辑器没展示的字段不能在保存时被静默清空。
        var saved = CustomerModuleStore.Load(h.Path).Modules.Single();
        saved.Items.Single().ConfigPaths.Should().ContainSingle().Which.Name.Should().Be("item-conf");
        saved.Items.Single().LogPaths.Should().ContainSingle().Which.Path.Should().Be("C:\\i.log");
    }

    [Fact]
    public void Edit_without_selection_reports_no_selection()
    {
        using var h = Create();

        h.Vm.EditCommand.Execute(null);

        h.Vm.Status.Should().Be(UiStrings.CustomerNoSelection);
        h.Vm.IsEditorOpen.Should().BeFalse();
    }

    // ---- 删除 ----

    [Fact]
    public void Delete_requires_second_click_then_removes_everything()
    {
        using var h = Create(Existing());

        h.Vm.DeleteCommand.Execute(null);
        h.Vm.Status.Should().Contain("我的工具");
        h.Registry.Resolve(new ModuleFlag("my-tools")).Should().NotBeNull(); // 第一次只提示

        h.Vm.DeleteCommand.Execute(null);
        h.Registry.Resolve(new ModuleFlag("my-tools")).Should().BeNull();
        h.Pages.Find("module:my-tools").Should().BeNull();
        h.Sidebar.AllItems.Should().NotContain(i => i.Flag.Name == "my-tools");
        CustomerModuleStore.Load(h.Path).Modules.Should().BeEmpty();
        h.Vm.Modules.Should().BeEmpty();
        h.Vm.HasModules.Should().BeFalse();
    }

    [Fact]
    public void Delete_pending_state_resets_when_selection_changes()
    {
        using var h = Create(Existing("one", "一"), Existing("two", "二"));

        h.Vm.SelectedModule = h.Vm.Modules.Single(m => m.Id == "one");
        h.Vm.DeleteCommand.Execute(null); // 待确认 one
        h.Vm.SelectedModule = h.Vm.Modules.Single(m => m.Id == "two");
        h.Vm.DeleteCommand.Execute(null); // 命中"选中变化即清待确认" → 仅提示 two

        h.Registry.Resolve(new ModuleFlag("one")).Should().NotBeNull();
        h.Registry.Resolve(new ModuleFlag("two")).Should().NotBeNull();
        h.Vm.Status.Should().Contain("二");
    }

    // ---- 侧栏重建 ----

    [Fact]
    public void Reload_keeps_selected_module_and_raises_event()
    {
        var descriptors = new[]
        {
            new ModuleDescriptor { Flag = new ModuleFlag("nginx"), Category = ModuleCategory.WebServer, ImplementationType = "X" },
            new ModuleDescriptor { Flag = new ModuleFlag("php"), Category = ModuleCategory.Language, ImplementationType = "X" },
        };
        var vm = new MainViewModel(descriptors, new ModuleRuntimeStore(new StubLifecycle(), new StubStore()));
        vm.SelectModule(vm.AllItems.Single(i => i.Flag.Name == "php"));
        var raised = 0;
        vm.Reloaded += () => raised++;

        var renamed = descriptors[1] with { DisplayName = "PHP 8" };
        vm.Reload(new[] { descriptors[0], renamed });

        raised.Should().Be(1);
        vm.SelectedModule!.Flag.Name.Should().Be("php");
        vm.AllItems.Single(i => i.Flag.Name == "php").DisplayName.Should().Be("PHP 8");
    }

    [Fact]
    public void Reload_falls_back_when_selected_module_disappears()
    {
        var nginx = new ModuleDescriptor { Flag = new ModuleFlag("nginx"), Category = ModuleCategory.WebServer, ImplementationType = "X" };
        var php = new ModuleDescriptor { Flag = new ModuleFlag("php"), Category = ModuleCategory.Language, ImplementationType = "X" };
        var vm = new MainViewModel(new[] { nginx, php }, new ModuleRuntimeStore(new StubLifecycle(), new StubStore()));
        vm.SelectModule(vm.AllItems.Single(i => i.Flag.Name == "php"));

        vm.Reload(new[] { nginx });

        vm.SelectedModule!.Flag.Name.Should().Be("nginx");
        vm.Groups.Should().ContainSingle();
    }

    // ---- 勾选即提权 ----

    [Fact]
    public void Restart_entry_appears_only_after_ticking_sudo()
    {
        using var h = CreateWith(
            new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation()), exitAfterRestart: null);

        h.Vm.NewCommand.Execute(null);
        h.Vm.CanRestartElevated.Should().BeFalse("新执行项默认不勾「需要管理员权限」");

        h.Vm.EditItems[0].IsSudo = true;
        h.Vm.CanRestartElevated.Should().BeTrue("勾选后应就地给出提权入口");

        h.Vm.EditItems[0].IsSudo = false;
        h.Vm.CanRestartElevated.Should().BeFalse("取消勾选后入口应收回");
    }

    [Fact]
    public void Restart_entry_hidden_when_elevation_cannot_help()
    {
        // 已是管理员：重启换不来更高权限。
        using (var elevated = CreateWith(
            new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation { Status = ElevationStatus.Elevated }), null))
        {
            elevated.Vm.NewCommand.Execute(null);
            elevated.Vm.EditItems[0].IsSudo = true;
            elevated.Vm.CanRestartElevated.Should().BeFalse();
        }

        // 平台无提权概念：重启也没用。
        using (var unsupported = CreateWith(
            new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation { Status = ElevationStatus.Unsupported }), null))
        {
            unsupported.Vm.NewCommand.Execute(null);
            unsupported.Vm.EditItems[0].IsSudo = true;
            unsupported.Vm.CanRestartElevated.Should().BeFalse();
        }

        // 无运行时（只读展示）：没有可执行的提权通道。
        using (var readonlyVm = Create())
        {
            readonlyVm.Vm.NewCommand.Execute(null);
            readonlyVm.Vm.EditItems[0].IsSudo = true;
            readonlyVm.Vm.CanRestartElevated.Should().BeFalse();
        }
    }

    [Fact]
    public void Restart_command_restarts_once_then_exits()
    {
        var elevation = new FakeElevation();
        var exited = 0;
        using var h = CreateWith(
            new CustomerModuleRuntime(new NoopExecutor(), elevation), exitAfterRestart: () => exited++);

        h.Vm.NewCommand.Execute(null);
        h.Vm.EditItems[0].IsSudo = true;
        h.Vm.RestartElevatedCommand.Execute(null);

        elevation.RestartCount.Should().Be(1);
        // 只拉起不退出会留下两个实例并存——退出由组合根注入的回调负责。
        exited.Should().Be(1);
    }

    [Fact]
    public void Restart_command_is_noop_without_sudo_item()
    {
        var elevation = new FakeElevation();
        var exited = 0;
        using var h = CreateWith(
            new CustomerModuleRuntime(new NoopExecutor(), elevation), exitAfterRestart: () => exited++);

        h.Vm.NewCommand.Execute(null);
        h.Vm.RestartElevatedCommand.Execute(null);

        elevation.RestartCount.Should().Be(0);
        exited.Should().Be(0);
    }
}
