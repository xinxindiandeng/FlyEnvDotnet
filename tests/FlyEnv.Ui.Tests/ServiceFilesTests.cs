using System.IO;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 服务页「日志/配置」页签的单测：加载、保存、未定位时的降级、日志 tail。
/// 这些命令都直接读写磁盘（不是纯函数），所以必须用真实临时目录跑，
/// 只测静态辅助（TryFindConfigFile/Tail）不足以证明「点了按钮真的读到了」。
/// 目录打开（OpenConfigDir/OpenLogsDir）只测「未定位 → 提示」这一支：
/// 成功路径会拉起系统文件管理器，在 CI 上是副作用而不是断言。
/// </summary>
public sealed class ServiceFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "flyenv-ui-files-" + Guid.NewGuid().ToString("N"));

    public ServiceFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* 句柄未释放：临时目录留给系统清理，不掩盖断言结果 */ }
    }

    private ServiceManagementViewModel NewVm(string? extractDir, string? logsDir = null)
    {
        var store = new StubStore(extractDir);
        return new ServiceManagementViewModel(
            new ModuleRuntimeStore(new StubLifecycle(), store),
            store,
            new ModuleFlag("nginx"),
            logsDir ?? Path.Combine(_root, "global-logs"));
    }

    [Fact(DisplayName = "配置页：有 conf/*.conf → 读入内容且 ConfigPath 指向该文件")]
    public async Task LoadConfig_FindsConfFile()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(Path.Combine(extract, "conf"));
        var confPath = Path.Combine(extract, "conf", "nginx.conf");
        await File.WriteAllTextAsync(confPath, "worker_processes 1;");
        var vm = NewVm(extract);

        await vm.LoadConfigCommand.ExecuteAsync(null);

        vm.ConfigPath.Should().Be(confPath);
        vm.ConfigText.Should().Be("worker_processes 1;");
    }

    [Fact(DisplayName = "配置页：安装目录里没有配置文件 → 显示占位提示（不是空白编辑器）")]
    public async Task LoadConfig_NoFile_ShowsPlaceholder()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(extract);
        var vm = NewVm(extract);

        await vm.LoadConfigCommand.ExecuteAsync(null);

        vm.ConfigPath.Should().BeNull();
        vm.ConfigText.Should().Be(UiStrings.StatusNoConfig);
    }

    [Fact(DisplayName = "配置页：保存 → 写回原路径（编辑后的内容真的落盘）")]
    public async Task SaveConfig_WritesBackToSamePath()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(Path.Combine(extract, "conf"));
        var confPath = Path.Combine(extract, "conf", "nginx.conf");
        await File.WriteAllTextAsync(confPath, "old");
        var vm = NewVm(extract);
        await vm.LoadConfigCommand.ExecuteAsync(null);

        vm.ConfigText = "worker_processes 4;";
        await vm.SaveConfigCommand.ExecuteAsync(null);

        (await File.ReadAllTextAsync(confPath)).Should().Be("worker_processes 4;");
        vm.StatusText.Should().Contain(confPath);
    }

    [Fact(DisplayName = "配置页：未定位到配置就点保存 → 提示而不是写空文件")]
    public async Task SaveConfig_WithoutPath_DoesNotWrite()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(extract);
        var vm = NewVm(extract);
        await vm.LoadConfigCommand.ExecuteAsync(null);
        vm.ConfigText = "should not land anywhere";

        await vm.SaveConfigCommand.ExecuteAsync(null);

        vm.StatusText.Should().Be(UiStrings.StatusNoConfig);
        Directory.EnumerateFiles(extract, "*", SearchOption.AllDirectories)
            .Should().BeEmpty("没有目标路径时不能凭空造一个配置文件出来");
    }

    [Fact(DisplayName = "配置页：未定位到配置就点「打开目录」→ 提示，不拉起文件管理器")]
    public void OpenConfigDir_WithoutPath_Hints()
    {
        var vm = NewVm(null);

        vm.OpenConfigDirCommand.Execute(null);

        vm.StatusText.Should().Be(UiStrings.StatusNoConfig);
    }

    [Fact(DisplayName = "日志页：模块 logs/ 下最新日志 → 返回尾部内容")]
    public async Task ReadLogs_UsesModuleLogsDirectory()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        var logs = Path.Combine(extract, "logs");
        Directory.CreateDirectory(logs);
        await File.WriteAllTextAsync(Path.Combine(logs, "error.log"), "line1\nline2");
        var vm = NewVm(extract);

        var text = await vm.ReadLogsAsync(null);

        text.Should().Be("line1" + Environment.NewLine + "line2");
    }

    [Fact(DisplayName = "日志页：kind 过滤只取匹配文件（错误日志页签不会显示访问日志）")]
    public async Task ReadLogs_FiltersByKind()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        var logs = Path.Combine(extract, "logs");
        Directory.CreateDirectory(logs);
        await File.WriteAllTextAsync(Path.Combine(logs, "error.log"), "ERR");
        await File.WriteAllTextAsync(Path.Combine(logs, "access.log"), "ACC");
        // 让 access.log 更新，验证「取最新」不会盖过 kind 过滤。
        File.SetLastWriteTimeUtc(Path.Combine(logs, "access.log"), DateTime.UtcNow);
        var vm = NewVm(extract);

        var text = await vm.ReadLogsAsync("error");

        text.Should().Be("ERR");
    }

    [Fact(DisplayName = "日志页：没有任何日志 → 占位提示（不是空白）")]
    public async Task ReadLogs_NoLogs_ShowsPlaceholder()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(extract);
        var vm = NewVm(extract);

        var text = await vm.ReadLogsAsync(null);

        text.Should().Be(UiStrings.StatusNoLogs);
    }

    [Fact(DisplayName = "日志页：全局日志目录兜底（模块目录没日志时）")]
    public async Task ReadLogs_FallsBackToGlobalLogs()
    {
        var globalLogs = Path.Combine(_root, "global-logs");
        Directory.CreateDirectory(globalLogs);
        await File.WriteAllTextAsync(Path.Combine(globalLogs, "app.log"), "global");
        var vm = NewVm(null, globalLogs);

        var text = await vm.ReadLogsAsync(null);

        text.Should().Be("global");
    }

    // ---- 编码与写回安全：服务配置最常见的两类数据损坏 ----

    [Fact(DisplayName = "配置页：非 UTF-8 配置（GBK 字节）→ 提示且禁止保存，不写回乱码")]
    public async Task LoadConfig_NonUtf8_BlocksSave()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(Path.Combine(extract, "conf"));
        var confPath = Path.Combine(extract, "conf", "nginx.conf");
        // GBK 的「你」= C4 E3，不是合法 UTF-8 序列：按 UTF-8 解会变成替换字符。
        await File.WriteAllBytesAsync(confPath, new byte[] { 0x23, 0x20, 0xC4, 0xE3, 0x0A });
        var before = await File.ReadAllBytesAsync(confPath);
        var vm = NewVm(extract);

        await vm.LoadConfigCommand.ExecuteAsync(null);

        vm.StatusText.Should().Be(UiStrings.StatusConfigLossy);
        // 关键：即使点了保存，也不能把"已丢字符的文本"写回磁盘。
        vm.ConfigText = "# 已改";
        await vm.SaveConfigCommand.ExecuteAsync(null);
        (await File.ReadAllBytesAsync(confPath)).Should().Equal(before, "非 UTF-8 文件一个字节都不该被改写");
    }

    [Fact(DisplayName = "配置页：超过 4 MiB → 不加载内容，提示用外部编辑器")]
    public async Task LoadConfig_TooLarge_DoesNotLoad()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(Path.Combine(extract, "conf"));
        var confPath = Path.Combine(extract, "conf", "huge.conf");
        // 稀疏写：只写够长度，避免测试真的落 4 MB 数据。
        await using (var fs = new FileStream(confPath, FileMode.Create, FileAccess.Write))
            fs.SetLength(FlyEnv.Application.TextFiles.ConfigTextFile.MaxBytes + 1);
        var vm = NewVm(extract);

        await vm.LoadConfigCommand.ExecuteAsync(null);

        vm.ConfigText.Should().Contain("未加载");
        vm.StatusText.Should().Contain("未加载");
    }

    [Fact(DisplayName = "配置页：保存后生成 .bak 备份（改坏了还能找回上一版）")]
    public async Task SaveConfig_CreatesBackup()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(Path.Combine(extract, "conf"));
        var confPath = Path.Combine(extract, "conf", "nginx.conf");
        await File.WriteAllTextAsync(confPath, "worker_processes 1;");
        var vm = NewVm(extract);
        await vm.LoadConfigCommand.ExecuteAsync(null);

        vm.ConfigText = "worker_processes 8;";
        await vm.SaveConfigCommand.ExecuteAsync(null);

        var backup = confPath + FlyEnv.Application.TextFiles.ConfigTextFile.BackupSuffix;
        File.Exists(backup).Should().BeTrue();
        (await File.ReadAllTextAsync(backup)).Should().Be("worker_processes 1;");
    }

    [Fact(DisplayName = "配置页：CRLF 配置保存后仍是 CRLF（不把 Windows 配置改成 LF）")]
    public async Task SaveConfig_PreservesCrlf()
    {
        var extract = Path.Combine(_root, "modules", "nginx", "1.27.0");
        Directory.CreateDirectory(Path.Combine(extract, "conf"));
        var confPath = Path.Combine(extract, "conf", "nginx.conf");
        await File.WriteAllTextAsync(confPath, "a=1\r\nb=2\r\n");
        var vm = NewVm(extract);
        await vm.LoadConfigCommand.ExecuteAsync(null);

        vm.ConfigText = "a=1\nb=3"; // 编辑器内部是 \n
        await vm.SaveConfigCommand.ExecuteAsync(null);

        (await File.ReadAllTextAsync(confPath)).Should().Be("a=1\r\nb=3", "行尾必须按原文件还原");
    }

    // ---- 测试替身 ----

    private sealed class StubStore : IPackageStore
    {
        private readonly string? _extractDir;
        public StubStore(string? extractDir) => _extractDir = extractDir;

        public IReadOnlyList<PackageIndexEntry> Entries { get; set; } = Array.Empty<PackageIndexEntry>();
        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct)
            => Task.FromResult<PackageIndexEntry?>(null);

        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<PackageIndexEntry>>(_extractDir is null
                ? Array.Empty<PackageIndexEntry>()
                : new[]
                {
                    new PackageIndexEntry
                    {
                        Identity = new PackageIdentity
                        {
                            App = new ModuleFlag("nginx"),
                            Version = "1.27.0",
                        },
                        State = PackageState.Installed,
                        ExtractDir = _extractDir,
                        ZipPath = string.Empty,
                        Url = string.Empty,
                    },
                });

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
}
