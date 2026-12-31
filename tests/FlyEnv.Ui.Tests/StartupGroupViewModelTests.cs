using System.Globalization;
using System.IO;
using System.Text.Json;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 启动组单测（设置扩充）：勾选 → 存盘 → 重载回填 → 一键启动。
/// 关键语义（错了会让用户「明明勾了却没启动」）：①只列生命周期模块；
/// ②未安装的模块启动组里跳过而不算失败（启动组=尽量启动已装）；③存盘/载入损坏都不崩。
/// </summary>
public sealed class StartupGroupViewModelTests
{
    private static ModuleDescriptor Module(string flag, bool isService = true) => new()
    {
        Flag = new ModuleFlag(flag),
        Category = ModuleCategory.WebServer,
        ImplementationType = "X",
        IsService = isService,
    };

    // ---- 内存文件替身（与 SettingsPersistenceTests 同型） ----

    private sealed class MemoryFiles
    {
        public readonly Dictionary<string, string> Files = new();
        public Task<string> Read(string path, CancellationToken ct)
            => Task.FromResult(Files.TryGetValue(path, out var text) ? text : "{}");
        public Task Write(string path, string text, CancellationToken ct)
        {
            Files[path] = text;
            return Task.CompletedTask;
        }
    }

    private static StartupGroupViewModel NewVm(
        MemoryFiles io, StubStore store, StubLifecycle lifecycle, params ModuleDescriptor[] descriptors)
        => new(new ModuleRuntimeStore(lifecycle, store), new StubRegistry(descriptors), "startup-groups.json",
            io.Read, io.Write);

    [Fact(DisplayName = "启动组：只列生命周期模块（工具型不出现，避免勾了也启不动）")]
    public async Task Modules_OnlyLifecycleFlags()
    {
        var vm = NewVm(new MemoryFiles(), new StubStore(), new StubLifecycle(),
            Module("nginx"), Module("git", isService: false), Module("php"));

        await vm.LoadCompleted;

        vm.Modules.Select(m => m.Flag).Should().BeEquivalentTo(new[] { "nginx", "php" });
    }

    [Fact(DisplayName = "启动组：载入已保存组 → 回填勾选，未在组内的保持不勾")]
    public async Task Load_RestoresSelection()
    {
        var io = new MemoryFiles();
        io.Files["startup-groups.json"] = """{"group":["nginx"]}""";

        var vm = NewVm(io, new StubStore(), new StubLifecycle(), Module("nginx"), Module("php"));
        await vm.LoadCompleted;

        vm.Modules.Single(m => m.Flag == "nginx").Selected.Should().BeTrue();
        vm.Modules.Single(m => m.Flag == "php").Selected.Should().BeFalse();
    }

    [Fact(DisplayName = "启动组：文件损坏 → 全不勾（fail-closed，不猜用户意图）")]
    public async Task Load_CorruptFile_SelectsNothing()
    {
        var io = new MemoryFiles();
        io.Files["startup-groups.json"] = "{ this is not json";

        var vm = NewVm(io, new StubStore(), new StubLifecycle(), Module("nginx"), Module("php"));
        await vm.LoadCompleted;

        vm.Modules.Should().OnlyContain(m => !m.Selected);
    }

    [Fact(DisplayName = "启动组：group 字段类型错误（数字）→ 全不勾，不抛")]
    public async Task Load_WrongShape_SelectsNothing()
    {
        var io = new MemoryFiles();
        io.Files["startup-groups.json"] = """{"group":42}""";

        var vm = NewVm(io, new StubStore(), new StubLifecycle(), Module("nginx"));
        await vm.LoadCompleted;

        vm.Modules.Should().OnlyContain(m => !m.Selected);
    }

    [Fact(DisplayName = "启动组：保存 → 只写勾选的 flag（JSON group 数组）")]
    public async Task Save_WritesSelectedFlags()
    {
        var io = new MemoryFiles();
        var vm = NewVm(io, new StubStore(), new StubLifecycle(), Module("nginx"), Module("php"), Module("mysql"));
        await vm.LoadCompleted;

        vm.Modules.Single(m => m.Flag == "nginx").Selected = true;
        vm.Modules.Single(m => m.Flag == "mysql").Selected = true;
        await vm.SaveGroupCommand.ExecuteAsync(null);

        using var doc = JsonDocument.Parse(io.Files["startup-groups.json"]);
        var saved = doc.RootElement.GetProperty("group").EnumerateArray()
            .Select(x => x.GetString()).ToArray();
        saved.Should().BeEquivalentTo(new[] { "nginx", "mysql" });
        vm.StatusText.Should().Be(string.Format(
            CultureInfo.CurrentCulture, UiStrings.SiteGroupSaved, 2));
    }

    [Fact(DisplayName = "启动组：写盘失败 → 失败文案带原因，不冒泡")]
    public async Task Save_WriteThrows_ReportsFailure()
    {
        var vm = new StartupGroupViewModel(
            new ModuleRuntimeStore(new StubLifecycle(), new StubStore()),
            new StubRegistry(new[] { Module("nginx") }),
            "startup-groups.json",
            (_, _) => Task.FromResult("{}"),
            (_, _, _) => throw new IOException("read-only fs"));
        await vm.LoadCompleted;

        var act = () => vm.SaveGroupCommand.ExecuteAsync(null);

        await act.Should().NotThrowAsync();
        vm.StatusText.Should().Contain(nameof(IOException));
        vm.StatusText.Should().NotContain("read-only fs");
    }

    [Fact(DisplayName = "一键启动组：未安装的跳过、已装的启动，全部成功 → 成功文案")]
    public async Task StartGroup_SkipsUninstalled_StartsInstalled()
    {
        var store = new StubStore();
        store.Add("nginx", "1.27.0");
        var lifecycle = new StubLifecycle();
        var vm = NewVm(new MemoryFiles(), store, lifecycle, Module("nginx"), Module("php"));
        await vm.LoadCompleted;

        // 勾上全部（不是断言——第一版把它写成 OnlyContain 断言，等于「什么都没勾就断言全勾了」）。
        foreach (var choice in vm.Modules)
            choice.Selected = true;
        await vm.StartGroupCommand.ExecuteAsync(null);

        lifecycle.Started.Should().ContainSingle()
            .Which.Should().Be(new ModuleFlag("nginx"));
        vm.StatusText.Should().Be(UiStrings.SiteGroupStarted);
    }

    [Fact(DisplayName = "一键启动组：有模块启动失败 → 聚结失败计数（不中断其余模块）")]
    public async Task StartGroup_Failure_IsCounted()
    {
        var store = new StubStore();
        store.Add("nginx", "1.27.0");
        store.Add("php", "8.3.0");
        var lifecycle = new StubLifecycle { FailFor = "php" };
        var vm = NewVm(new MemoryFiles(), store, lifecycle, Module("nginx"), Module("php"));
        await vm.LoadCompleted;

        // 勾上全部（不是断言——第一版把它写成 OnlyContain 断言，等于「什么都没勾就断言全勾了」）。
        foreach (var choice in vm.Modules)
            choice.Selected = true;
        await vm.StartGroupCommand.ExecuteAsync(null);

        lifecycle.Started.Should().BeEquivalentTo(new[] { new ModuleFlag("nginx"), new ModuleFlag("php") },
            "失败也要继续启下一个，否则一个坏模块拖死整组");
        vm.StatusText.Should().Be(string.Format(
            CultureInfo.CurrentCulture, UiStrings.ModuleOpsFailed, 1));
    }

    // ---- 测试替身 ----

    private sealed class StubStore : IPackageStore
    {
        private readonly List<PackageIndexEntry> _entries = new();

        public void Add(string app, string version) => _entries.Add(new PackageIndexEntry
        {
            Identity = new PackageIdentity
            {
                App = new ModuleFlag(app),
                Version = version,
            },
            State = PackageState.Installed,
            ExtractDir = "x",
            ZipPath = string.Empty,
            Url = string.Empty,
        });

        public IReadOnlyList<PackageIndexEntry> Entries => _entries;
        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct)
            => Task.FromResult<PackageIndexEntry?>(null);
        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<PackageIndexEntry>>(
                flag is null ? _entries : _entries.Where(e => e.Identity.App == flag).ToArray());
        public Task RemoveAsync(PackageIdentity id, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class StubLifecycle : ILifecycleCoordinator
    {
        public List<ModuleFlag> Started { get; } = new();

        /// <summary>让该模块的启动返回失败（验证「失败聚结」而不是中断）。</summary>
        public string? FailFor { get; init; }

        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
        {
            Started.Add(flag);
            return Task.FromResult(flag.Name == FailFor
                ? OperationResult.Fail(new ErrorEnvelope { Code = new ErrorCode("boom"), Message = "boom" })
                : OperationResult.Ok());
        }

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
        public IReadOnlyList<ServiceRuntimeEntry> RunningServices() => Array.Empty<ServiceRuntimeEntry>();
        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct) => Task.CompletedTask;
        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct) => Task.FromResult(new RuntimeReconcileResult());
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => null;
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
}
