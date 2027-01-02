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
/// X4 服务管理页 VM 单测（P3 验收清单 8）。
/// 覆盖：版本列表联动（仅 Installed）/ 启停命令 / 状态事件驱动运行态 / 日志与配置定位。
/// </summary>
public sealed class ServiceManagementViewModelTests
{
    private static readonly ModuleFlag Nginx = new("nginx");

    // ---- 测试替身 ----

    /// <summary>包存储替身：ListAsync 返回预设条目（含非 Installed 干扰项）。</summary>
    private sealed class StubStore : IPackageStore
    {
        public IReadOnlyList<PackageIndexEntry> Entries { get; set; } = Array.Empty<PackageIndexEntry>();

        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct) => Task.FromResult<PackageIndexEntry?>(null);
        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct) => Task.FromResult(Entries);
        public Task RemoveAsync(PackageIdentity id, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>生命周期替身：记录启停调用；Runtime 由测试驱动（Start 后置 Running 登记）。</summary>
    private sealed class StubLifecycle : ILifecycleCoordinator
    {
        public ServiceRuntimeEntry? Runtime { get; set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public string? LastStartVersion { get; private set; }

        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
        {
            StartCalls++;
            LastStartVersion = version;
            Runtime = new ServiceRuntimeEntry { Flag = flag, Version = version, Pid = 42, State = ServiceRunState.Running };
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        {
            StopCalls++;
            Runtime = null;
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
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => Runtime;
        public IReadOnlyList<ServiceRuntimeEntry> RunningServices()
            => Runtime is null ? Array.Empty<ServiceRuntimeEntry>() : new[] { Runtime };
        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct)
            => Task.FromResult(new RuntimeReconcileResult());
        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct) => Task.CompletedTask;
    }

    // ---- 用例 ----

    [Fact]
    public async Task Refresh_Should_List_Installed_Only_And_Select_First()
    {
        var store = new StubStore
        {
            Entries = new[]
            {
                Entry("8.2", PackageState.Installed),
                Entry("8.3", PackageState.Installed),
                Entry("8.4", PackageState.Downloading), // 非 Installed：不应出现
            },
        };
        var vm = new ServiceManagementViewModel(new ModuleRuntimeStore(new StubLifecycle(), store), store, Nginx, "logs");

        await vm.RefreshCommand.ExecuteAsync(null);

        vm.InstalledVersions.Should().BeEquivalentTo(new[] { "8.3", "8.2" });
        vm.SelectedVersion.Should().Be("8.3"); // 降序首个 = 最新
    }

    [Fact]
    public async Task Refresh_WithoutInstalled_Should_Hint_Install_First()
    {
        var vm = new ServiceManagementViewModel(new ModuleRuntimeStore(new StubLifecycle(), new StubStore()), new StubStore(), Nginx, "logs");

        await vm.RefreshCommand.ExecuteAsync(null);

        vm.InstalledVersions.Should().BeEmpty();
        vm.StatusText.Should().Contain("安装");
    }

    [Fact]
    public async Task Start_WithoutSelection_Should_Hint_Select_First()
    {
        var lifecycle = new StubLifecycle();
        var vm = new ServiceManagementViewModel(new ModuleRuntimeStore(lifecycle, new StubStore()), new StubStore(), Nginx, "logs");

        await vm.StartCommand.ExecuteAsync(null);

        lifecycle.StartCalls.Should().Be(0);
        vm.StatusText.Should().Contain("选择");
    }

    [Fact]
    public async Task Start_Should_Call_Lifecycle_And_Update_Runtime()
    {
        var lifecycle = new StubLifecycle();
        var store = new StubStore { Entries = new[] { Entry("8.3", PackageState.Installed) } };
        var vm = new ServiceManagementViewModel(new ModuleRuntimeStore(lifecycle, store), store, Nginx, "logs");

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.StartCommand.ExecuteAsync(null);

        lifecycle.StartCalls.Should().Be(1);
        lifecycle.LastStartVersion.Should().Be("8.3");
        vm.Runtime.Should().NotBeNull();
        vm.Runtime!.Pid.Should().Be(42);
        vm.StatusText.Should().Contain("已启动");
    }

    [Fact]
    public async Task Stop_Should_Call_Lifecycle_And_Clear_Runtime()
    {
        var lifecycle = new StubLifecycle
        {
            Runtime = new ServiceRuntimeEntry { Flag = Nginx, Version = "8.3", Pid = 42, State = ServiceRunState.Running },
        };
        var vm = new ServiceManagementViewModel(new ModuleRuntimeStore(lifecycle, new StubStore()), new StubStore(), Nginx, "logs");

        await vm.StopCommand.ExecuteAsync(null);

        lifecycle.StopCalls.Should().Be(1);
        vm.Runtime.Should().BeNull();
        vm.StatusText.Should().Contain("已停止");
    }

    [Fact]
    public void OnStatusChanged_Stopped_Should_Clear_Runtime()
    {
        var lifecycle = new StubLifecycle
        {
            Runtime = new ServiceRuntimeEntry { Flag = Nginx, Version = "8.3", Pid = 42, State = ServiceRunState.Running },
        };
        var vm = new ServiceManagementViewModel(new ModuleRuntimeStore(lifecycle, new StubStore()), new StubStore(), Nginx, "logs");
        vm.Runtime.Should().NotBeNull();

        vm.OnStatusChanged(new ServiceStatusChanged { Flag = Nginx, State = ServiceRunState.Stopped });

        vm.Runtime.Should().BeNull();
    }

    [Fact]
    public void OnStatusChanged_OtherModule_Should_Be_Ignored()
    {
        var lifecycle = new StubLifecycle
        {
            Runtime = new ServiceRuntimeEntry { Flag = Nginx, Version = "8.3", Pid = 42, State = ServiceRunState.Running },
        };
        var vm = new ServiceManagementViewModel(new ModuleRuntimeStore(lifecycle, new StubStore()), new StubStore(), Nginx, "logs");

        // 其他模块停止：不应清空本模块运行态。
        vm.OnStatusChanged(new ServiceStatusChanged { Flag = new ModuleFlag("mysql"), State = ServiceRunState.Stopped });

        vm.Runtime.Should().NotBeNull();
    }

    [Fact]
    public void TryFindLatestLog_Should_Pick_Newest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "flyenv-ui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var old = Path.Combine(dir, "a.log");
            var latest = Path.Combine(dir, "b.log");
            File.WriteAllText(old, "old");
            File.WriteAllText(latest, "new");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));

            ServiceManagementViewModel.TryFindLatestLog(dir).Should().Be(latest);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Tail_Should_Return_Last_Lines()
    {
        var path = Path.Combine(Path.GetTempPath(), "flyenv-ui-tests-" + Guid.NewGuid().ToString("N") + ".log");
        File.WriteAllLines(path, new[] { "1", "2", "3", "4", "5" });
        try
        {
            ServiceManagementViewModel.Tail(path, 2).Should().Be($"4{Environment.NewLine}5");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact(DisplayName = "日志页签：超尾部窗口的大文件只读末尾，早行不出现")]
    public void Tail_LargeFile_Should_Read_Only_Tail_Window()
    {
        var path = Path.Combine(Path.GetTempPath(), "flyenv-ui-tests-" + Guid.NewGuid().ToString("N") + ".log");
        // 30 万行 × ~10 字符 ≈ 3 MB，远超 256 KiB 尾部窗口（nginx access.log 的真实量级）。
        using (var writer = new StreamWriter(path, append: false))
        {
            for (var i = 0; i < 300_000; i++)
                writer.WriteLine($"access-{i:D6}");
        }
        try
        {
            var tail = ServiceManagementViewModel.Tail(path, 3);
            var lines = tail.Split(Environment.NewLine);
            lines.Should().HaveCount(3);
            lines[^1].Should().Be("access-299999", "最后一行必须是文件真正的最后一行");
            tail.Should().NotContain("access-000000", "窗口之前的内容不该被读出来");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryFindConfigFile_Should_Prefer_Conf_Directory()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-ui-tests-" + Guid.NewGuid().ToString("N"));
        var conf = Path.Combine(root, "conf");
        Directory.CreateDirectory(conf);
        try
        {
            var inConf = Path.Combine(conf, "nginx.conf");
            File.WriteAllText(inConf, "server {}");
            var inRoot = Path.Combine(root, "php.ini");
            File.WriteAllText(inRoot, "; php");

            // conf/ 下 *.conf 优先于根目录 *.ini（nginx/php-fpm 约定）。
            ServiceManagementViewModel.TryFindConfigFile(root).Should().Be(inConf);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---- 工具 ----

    private static PackageIndexEntry Entry(string version, PackageState state) => new()
    {
        Identity = new PackageIdentity { App = Nginx, Version = version },
        State = state,
        ExtractDir = Path.Combine(Path.GetTempPath(), "flyenv-ui-tests", version),
    };
}
