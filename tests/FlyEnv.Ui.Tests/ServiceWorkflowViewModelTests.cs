using System.IO;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 服务管理页的**全流程**（包 → 服务 → 卸载）与失败语义。
///
/// 为什么单测也要"全链路"：这一层的每条命令都是"改状态 + 写文案"的组合，
/// 只测「启动成功文案对不对」会漏掉真正会咬人的顺序问题——
/// 卸载前有没有先停服、失败后列表有没有被误改、没接卸载能力时会不会删索引冒充成功。
/// 这些都不需要真进程，用替身就能把顺序与副作用钉死，且不依赖机器负载（不会偶发红）。
/// </summary>
public sealed class ServiceWorkflowViewModelTests
{
    private static readonly ModuleFlag Nginx = new("nginx");
    private static readonly ModuleFlag Mysql = new("mysql");

    // ---- 替身 ----

    /// <summary>包存储替身：可变列表，模拟卸载时条目真的消失。</summary>
    private sealed class Store : IPackageStore
    {
        public List<PackageIndexEntry> Entries { get; } = new();

        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct)
            => Task.FromResult(Entries.FirstOrDefault(e => e.Identity == id));

        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<PackageIndexEntry>>(
                flag is null ? Entries.ToArray() : Entries.Where(e => e.Identity.App == flag).ToArray());

        public Task RemoveAsync(PackageIdentity id, CancellationToken ct)
        {
            Entries.RemoveAll(e => e.Identity == id);
            return Task.CompletedTask;
        }
    }

    /// <summary>生命周期替身：记录调用顺序；可按模块注入启动/停止失败。</summary>
    private sealed class Lifecycle : ILifecycleCoordinator
    {
        private readonly Dictionary<string, ServiceRuntimeEntry> _running = new(StringComparer.OrdinalIgnoreCase);
        private int _pid = 100;

        public List<string> Calls { get; } = new();
        public HashSet<string> FailStartFor { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> FailStopFor { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void SeedRunning(ModuleFlag flag, string version)
            => _running[flag.Name] = new ServiceRuntimeEntry
            {
                Flag = flag, Version = version, Pid = ++_pid, State = ServiceRunState.Running,
            };

        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
        {
            Calls.Add("start:" + flag.Name);
            if (FailStartFor.Contains(flag.Name))
                return Task.FromResult(Fail("app.service.startFailed", "端口 80 已被占用"));
            _running[flag.Name] = new ServiceRuntimeEntry
            {
                Flag = flag, Version = version, Pid = ++_pid, State = ServiceRunState.Running,
            };
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        {
            Calls.Add("stop:" + flag.Name);
            if (FailStopFor.Contains(flag.Name))
                return Task.FromResult(Fail("app.service.stopFailed", "进程拒绝终止"));
            _running.Remove(flag.Name);
            return Task.FromResult(OperationResult.Ok());
        }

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
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag)
            => _running.TryGetValue(flag.Name, out var entry) ? entry : null;
        public IReadOnlyList<ServiceRuntimeEntry> RunningServices() => _running.Values.ToArray();
        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct) => Task.FromResult(new RuntimeReconcileResult());
        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct)
        {
            _running.Remove(flag.Name);
            return Task.CompletedTask;
        }

        private static OperationResult Fail(string code, string message)
            => OperationResult.Fail(new ErrorEnvelope { Code = new ErrorCode(code), Message = message });
    }

    private static PackageIndexEntry Entry(ModuleFlag flag, string version, PackageState state = PackageState.Installed) => new()
    {
        Identity = new PackageIdentity { App = flag, Version = version },
        State = state,
        ExtractDir = Path.Combine(Path.GetTempPath(), "flyenv-ui-tests", flag.Name, version),
    };

    // ---- 用例 ----

    [Fact(DisplayName = "模块页闭环：刷新 → 启动 → 停止 → 卸载（列表清空、索引移除、状态为已卸载）")]
    public async Task ModulePage_RefreshStartStopUninstall_RunsThrough()
    {
        var store = new Store();
        store.Entries.Add(Entry(Nginx, "1.26.2"));
        var lifecycle = new Lifecycle();
        var uninstalled = new List<string>();

        var vm = new ServiceManagementViewModel(
            new ModuleRuntimeStore(lifecycle, store), store, Nginx, "logs",
            async (version, ct) =>
            {
                uninstalled.Add(version);
                var id = store.Entries.Single(e => e.Identity.Version == version).Identity;
                await store.RemoveAsync(id, ct).ConfigureAwait(false);
                return OperationResult.Ok();
            });

        await vm.RefreshCommand.ExecuteAsync(null);
        vm.InstalledVersions.Should().ContainSingle().Which.Should().Be("1.26.2");
        vm.SelectedVersion.Should().Be("1.26.2");

        await vm.StartCommand.ExecuteAsync(null);
        vm.Runtime.Should().NotBeNull("启动成功后运行态必须有登记");
        vm.StatusText.Should().Contain("已启动");

        await vm.StopCommand.ExecuteAsync(null);
        vm.Runtime.Should().BeNull("停止成功后运行态必须清空");
        vm.StatusText.Should().Contain("已停止");

        await vm.UninstallCommand.ExecuteAsync(null);
        uninstalled.Should().ContainSingle().Which.Should().Be("1.26.2");
        store.Entries.Should().BeEmpty("卸载后索引里不能再留着这条记录");
        vm.InstalledVersions.Should().BeEmpty("已安装列表必须跟着消失（否则用户还能对它点启动）");
        vm.StatusText.Should().Contain("已卸载");
        lifecycle.Calls.Should().ContainInOrder("start:nginx", "stop:nginx");
    }

    [Fact(DisplayName = "卸载：服务在跑 → 必须先停服再删（顺序错了就是删正在运行的文件）")]
    public async Task Uninstall_WhileRunning_StopsBeforeDeleting()
    {
        var store = new Store();
        store.Entries.Add(Entry(Nginx, "1.26.2"));
        var lifecycle = new Lifecycle();
        lifecycle.SeedRunning(Nginx, "1.26.2");

        var vm = new ServiceManagementViewModel(
            new ModuleRuntimeStore(lifecycle, store), store, Nginx, "logs",
            (version, ct) =>
            {
                // 卸载接缝与启停记录进同一个序列：只有同一个序列才能断言"先停后删"。
                lifecycle.Calls.Add("uninstall:" + version);
                return Task.FromResult(OperationResult.Ok());
            });

        await vm.RefreshCommand.ExecuteAsync(null);
        vm.Runtime.Should().NotBeNull("前置：服务正在运行");

        await vm.UninstallCommand.ExecuteAsync(null);

        lifecycle.Calls.Should().ContainInOrder("stop:nginx", "uninstall:1.26.2");
        vm.Runtime.Should().BeNull("卸载前必须已经停服");
    }

    [Fact(DisplayName = "卸载失败：状态栏只放错误码，诊断正文进悬停；版本不能被抹掉")]
    public async Task Uninstall_Failure_ShowsCodeAndDetail_KeepsVersion()
    {
        var store = new Store();
        store.Entries.Add(Entry(Nginx, "1.26.2"));
        var lifecycle = new Lifecycle();

        var vm = new ServiceManagementViewModel(
            new ModuleRuntimeStore(lifecycle, store), store, Nginx, "logs",
            (_, _) => Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("pkg.uninstall.unsafePath"),
                Message = "refused to delete /etc/passwd：路径不在托管根下",
            })));

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.UninstallCommand.ExecuteAsync(null);

        vm.StatusText.Should().Contain("pkg.uninstall.unsafePath", "状态栏 = 本地化前缀 + 错误码（可检索）");
        vm.StatusText.Should().NotContain("refused", "诊断正文不能进状态栏（非中文用户会看到中文报错）");
        vm.StatusDetail.Should().Contain("refused", "正文必须能在悬停里看到");
        store.Entries.Should().ContainSingle("卸载失败不能顺手把索引删掉，否则用户失去这条记录");
        vm.InstalledVersions.Should().Contain("1.26.2", "卸载失败后版本必须还在列表里，用户才能重试");
    }

    [Fact(DisplayName = "卸载：没接卸载能力 → 如实报失败，绝不删索引冒充成功")]
    public async Task Uninstall_WithoutSeam_ReportsFailure_AndLeavesStoreAlone()
    {
        var store = new Store();
        store.Entries.Add(Entry(Nginx, "1.26.2"));
        var vm = new ServiceManagementViewModel(
            new ModuleRuntimeStore(new Lifecycle(), store), store, Nginx, "logs"); // 不传卸载接缝

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.UninstallCommand.ExecuteAsync(null);

        vm.StatusText.Should().Contain("卸载失败").And.Contain(FailureText.NoCode);
        store.Entries.Should().ContainSingle("没能力删目录时删索引，就是上一版那个「假卸载」");
        vm.InstalledVersions.Should().Contain("1.26.2");
    }

    [Fact(DisplayName = "重启：在跑 → 先停后启；没在跑 → 等同启动")]
    public async Task Restart_StopsThenStarts_OrStartsWhenIdle()
    {
        var store = new Store();
        store.Entries.Add(Entry(Nginx, "1.26.2"));
        var lifecycle = new Lifecycle();
        lifecycle.SeedRunning(Nginx, "1.26.2");

        var vm = new ServiceManagementViewModel(new ModuleRuntimeStore(lifecycle, store), store, Nginx, "logs");
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.Runtime.Should().NotBeNull();

        await vm.RestartCommand.ExecuteAsync(null);
        lifecycle.Calls.Should().ContainInOrder("stop:nginx", "start:nginx");
        vm.Runtime.Should().NotBeNull("重启完必须是运行态");

        // 没在跑时点重启：只启动，不去发一个注定失败的停止。
        // 注意：上一段重启完服务是**在跑**的，必须先停掉才能构造「空闲」场景——
        // 否则这个 VM 一构造就有运行态，测的就不是「没在跑」那条分支了。
        (await lifecycle.StopAsync(Nginx, OperationSource.User, CancellationToken.None))
            .Succeeded.Should().BeTrue();
        lifecycle.Calls.Clear();

        var idle = new ServiceManagementViewModel(new ModuleRuntimeStore(lifecycle, store), store, Nginx, "logs");
        await idle.RefreshCommand.ExecuteAsync(null);
        idle.Runtime.Should().BeNull("前置：这个 VM 构造时服务没在跑");

        await idle.RestartCommand.ExecuteAsync(null);
        lifecycle.Calls.Should().ContainSingle().Which.Should().Be("start:nginx");
        idle.Runtime.Should().NotBeNull("没在跑时点重启，等价于启动");
    }

    [Fact(DisplayName = "批量启动：一个失败不中断其余，失败数如实聚结")]
    public async Task RunAll_Start_CountsFailures_AndContinues()
    {
        var store = new Store();
        store.Entries.Add(Entry(Nginx, "1.26.2"));
        store.Entries.Add(Entry(Mysql, "8.0.36"));
        var lifecycle = new Lifecycle();
        lifecycle.FailStartFor.Add("mysql");

        var runtime = new ModuleRuntimeStore(lifecycle, store);
        var failures = await runtime.RunAllAsync(new[] { Nginx, Mysql }, start: true);

        failures.Should().Be(1, "一个模块起不来，要如实计数，不能吞掉");
        lifecycle.Calls.Should().ContainInOrder("start:nginx", "start:mysql");
        runtime.Runtime(Nginx).Should().NotBeNull("前一个成功启动的模块不能因为后一个失败被回滚");
        runtime.Runtime(Mysql).Should().BeNull();
    }

    [Fact(DisplayName = "批量停止：只停运行中的（未运行的不发多余停止请求）")]
    public async Task RunAll_Stop_OnlyTouchesRunningServices()
    {
        var store = new Store();
        var lifecycle = new Lifecycle();
        lifecycle.SeedRunning(Nginx, "1.26.2");

        var runtime = new ModuleRuntimeStore(lifecycle, store);
        var failures = await runtime.RunAllAsync(new[] { Nginx, Mysql }, start: false);

        failures.Should().Be(0);
        lifecycle.Calls.Should().ContainSingle().Which.Should().Be("stop:nginx");
        runtime.RunningServices().Should().BeEmpty();
    }

    [Fact(DisplayName = "批量启动：未安装的模块直接跳过（不产生假失败）")]
    public async Task RunAll_Start_SkipsNotInstalled()
    {
        var store = new Store();
        var lifecycle = new Lifecycle();

        var runtime = new ModuleRuntimeStore(lifecycle, store);
        var failures = await runtime.RunAllAsync(new[] { Nginx }, start: true);

        failures.Should().Be(0, "没装过不是失败——商店里大半模块本来就没装");
        lifecycle.Calls.Should().BeEmpty("没装就没得启动，不该发请求");
    }
}
