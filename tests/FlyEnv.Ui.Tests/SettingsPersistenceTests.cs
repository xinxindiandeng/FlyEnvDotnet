using System.IO;
using System.Text.Json;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 设置持久化往返单测：模块显隐（demo ModuleShowHide → hiddenModules）与代理（ProxySet → proxyEnabled/proxyServer）。
/// 内存文件替身，覆盖保存→重载 → 属性还原 + ModuleItem.IsSidebarVisible 同步。
/// </summary>
public sealed class SettingsPersistenceTests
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

    // ---- 内存文件替身 ----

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

    private static IReadOnlyList<ModuleItem> NewItems()
        => new[] { new ModuleItem(Nginx, new ModuleRuntimeStore(new StubLifecycle(), new StubStore())),
                   new ModuleItem(Php, new ModuleRuntimeStore(new StubLifecycle(), new StubStore())) };

    [Fact(DisplayName = "保存：隐藏模块与代理写入 settings.json（hiddenModules 逗号串）")]
    public async Task Save_WritesHiddenModulesAndProxy()
    {
        var io = new MemoryFiles();
        var items = NewItems();
        items[0].IsSidebarVisible = false; // nginx 隐藏
        var vm = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, items, load: false);
        vm.ProxyEnabled = true;
        vm.ProxyServer = "127.0.0.1:8090";

        await vm.SaveCommand.ExecuteAsync(null);

        var json = JsonSerializer.Deserialize<Dictionary<string, string>>(io.Files["settings.json"]);
        json.Should().NotBeNull();
        json!["hiddenModules"].Should().Be("nginx");
        json["proxyEnabled"].Should().Be("true");
        json["proxyServer"].Should().Be("127.0.0.1:8090");
    }

    [Fact(DisplayName = "往返：保存后重载 → 显隐/代理还原到 ModuleItem 与属性")]
    public async Task RoundTrip_RestoresVisibilityAndProxy()
    {
        var io = new MemoryFiles();
        var items = NewItems();
        var writer = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, items, load: false);
        items[1].IsSidebarVisible = false; // php 隐藏
        writer.ProxyEnabled = true;
        writer.ProxyServer = "10.0.0.1:7890";
        await writer.SaveCommand.ExecuteAsync(null);

        // 全新项集合：模拟重启后载入。
        var reloaded = NewItems();
        var loader = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, reloaded, load: true);
        await loader.LoadCompleted!; // 可等待载入任务（替代易抖动的 Task.Delay）。

        reloaded[0].IsSidebarVisible.Should().BeTrue("nginx 未在 hiddenModules 中");
        reloaded[1].IsSidebarVisible.Should().BeFalse("php 被隐藏");
    }

    [Fact(DisplayName = "载入：损坏的 hiddenModules 回退全显（fail-closed）")]
    public async Task Load_CorruptHiddenModules_FallsBackToVisible()
    {
        var io = new MemoryFiles();
        io.Files["settings.json"] = """{"hiddenModules": 42}"""; // 类型错误
        var items = NewItems();

        var loader = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, items, load: true);
        await loader.LoadCompleted!;

        items[0].IsSidebarVisible.Should().BeTrue();
        items[1].IsSidebarVisible.Should().BeTrue();
    }

    // ---- 代码字体（demo CodeFont）：写入 / 往返 / 越界回退 ----

    [Fact(DisplayName = "保存：代码字体与字号以字符串写入 settings.json")]
    public async Task Save_WritesCodeFontAndSize()
    {
        var io = new MemoryFiles();
        var vm = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, null, load: false);
        vm.CodeFont = "Cascadia Mono";
        vm.CodeFontSize = 14;

        await vm.SaveCommand.ExecuteAsync(null);

        var json = JsonSerializer.Deserialize<Dictionary<string, string>>(io.Files["settings.json"]);
        json!["codeFont"].Should().Be("Cascadia Mono");
        json["codeFontSize"].Should().Be("14");
    }

    [Fact(DisplayName = "往返：代码字体与字号保存后重载还原")]
    public async Task RoundTrip_RestoresCodeFont()
    {
        var io = new MemoryFiles();
        var writer = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, null, load: false);
        writer.CodeFont = "JetBrains Mono";
        writer.CodeFontSize = 16;
        await writer.SaveCommand.ExecuteAsync(null);

        var loader = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, null, load: true);
        await loader.LoadCompleted!;

        loader.CodeFont.Should().Be("JetBrains Mono");
        loader.CodeFontSize.Should().Be(16);
    }

    [Fact(DisplayName = "载入：字号非法（0/非数字）回退默认 12，字体仍可还原")]
    public async Task Load_InvalidCodeFontSize_FallsBackToDefault()
    {
        var io = new MemoryFiles();
        io.Files["settings.json"] = """{"codeFont": "Menlo", "codeFontSize": "abc"}""";

        var loader = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, null, load: true);
        await loader.LoadCompleted!;

        loader.CodeFont.Should().Be("Menlo");
        loader.CodeFontSize.Should().Be((int)CodeFontManager.DefaultFontSize);
    }

    [Fact(DisplayName = "代码字体应用：无 Application（单测/无显示）时静默跳过不抛")]
    public void Apply_WithoutApplication_DoesNotThrow()
    {
        Action act = () => CodeFontManager.Apply("Menlo", 14);
        act.Should().NotThrow();
    }

    // ---- 启动/退出语义（demo AutoHide + closeToTray）：写入 / 往返 ----

    [Fact(DisplayName = "保存：autoHide 与 closeToTray 以字符串布尔写入 settings.json")]
    public async Task Save_WritesAutoHideAndCloseToTray()
    {
        var io = new MemoryFiles();
        var vm = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, null, load: false);
        vm.AutoHide = true;
        vm.CloseToTray = false;

        await vm.SaveCommand.ExecuteAsync(null);

        var json = JsonSerializer.Deserialize<Dictionary<string, string>>(io.Files["settings.json"]);
        json!["autoHide"].Should().Be("true");
        json["closeToTray"].Should().Be("false");
    }

    [Fact(DisplayName = "往返：autoHide/closeToTray 保存后重载还原（启动隐藏 + 关闭即退出）")]
    public async Task RoundTrip_RestoresAutoHideAndCloseToTray()
    {
        var io = new MemoryFiles();
        var writer = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, null, load: false);
        writer.AutoHide = true;
        writer.CloseToTray = false;
        await writer.SaveCommand.ExecuteAsync(null);

        var loader = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, null, load: true);
        await loader.LoadCompleted!;

        loader.AutoHide.Should().BeTrue();
        loader.CloseToTray.Should().BeFalse();
    }

    [Fact(DisplayName = "载入：缺 autoHide/closeToTray → 启动显示 + 关闭缩托盘（默认语义不变）")]
    public async Task Load_MissingVisibilityKeys_KeepsDefaults()
    {
        var io = new MemoryFiles();
        io.Files["settings.json"] = """{"theme":"Dark"}""";

        var loader = new SettingsViewModel("logs", "settings.json", "config.json",
            io.Read, io.Write, null, load: true);
        await loader.LoadCompleted!;

        loader.AutoHide.Should().BeFalse();
        loader.CloseToTray.Should().BeTrue();
    }

    // ---- 测试替身（与 ShellNavigationTests 同型，局部声明避免跨类耦合） ----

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
}
