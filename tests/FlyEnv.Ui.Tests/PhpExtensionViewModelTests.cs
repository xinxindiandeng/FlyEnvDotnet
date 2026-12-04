using System.IO;
using FluentAssertions;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Utilities;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Ui.ViewModels;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// PHP 扩展管理 VM 测试（FUNC-04 代表）：版本加载 / ini 解析合并 / 切换（启禁）未保存计数 / 保存落盘 / 版本切换重载。
/// 用临时目录 + 真实文件 IO（扩展 ini 编辑本质是文本文件操作，直测最贴近真实）。
/// </summary>
public sealed class PhpExtensionViewModelTests
{
    private const string IniContent =
        "extension_dir=\"ext\"\n" +
        "extension=curl\n" +
        ";extension=php_mbstring.dll\n" +
        ";zend_extension=opcache\n" +
        "max_execution_time=30\n";

    private static readonly ModuleFlag Php = new("php");

    /// <summary>包存储替身：按 flag/版本返回预设的已安装条目。</summary>
    private sealed class StubStore : IPackageStore
    {
        public IReadOnlyList<PackageIndexEntry> Entries { get; set; } = Array.Empty<PackageIndexEntry>();

        public Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct)
            => Task.FromResult<PackageIndexEntry?>(Entries.FirstOrDefault(e => e.Identity.App == id.App && e.Identity.Version == id.Version));
        public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
            => Task.FromResult(flag is null ? Entries : Entries.Where(e => e.Identity.App == flag).ToArray());
        public Task RemoveAsync(PackageIdentity id, CancellationToken ct) => Task.CompletedTask;
    }

    // 构造：临时根目录下 modules/php/<v>/etc/php.ini，返回 store + ini 路径。
    private static (StubStore Store, string IniPath, string Root) CreateInstalled(
        params string[] versions)
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-phpext-" + Guid.NewGuid().ToString("N"));
        var entries = new List<PackageIndexEntry>();
        foreach (var v in versions)
        {
            var dir = Path.Combine(root, "modules", "php", v);
            Directory.CreateDirectory(Path.Combine(dir, "etc"));
            File.WriteAllText(Path.Combine(dir, "etc", "php.ini"), IniContent);
            entries.Add(new PackageIndexEntry
            {
                Identity = new PackageIdentity { App = Php, Os = FlyEnv.Core.Platform.PlatformId.Windows, Arch = "x64", Version = v },
                State = PackageState.Installed,
                ExtractDir = dir,
                ZipPath = string.Empty,
                Url = string.Empty,
            });
        }
        var store = new StubStore { Entries = entries };
        return (store, Path.Combine(root, "modules", "php", versions[0], "etc", "php.ini"), root);
    }

    private static void DeleteRoot(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception) { /* 忽略清理异常 */ }
    }

    [Fact(DisplayName = "Refresh：多版本默认选最高版本并解析扩展")]
    public async Task Refresh_LoadsHighestVersionAndParses()
    {
        var (store, _, root) = CreateInstalled("8.2.0", "8.3.11");
        try
        {
            var vm = new PhpExtensionViewModel(store, Php);
            await vm.RefreshCommand.ExecuteAsync(null);

            vm.InstalledVersions.Should().Contain(new[] { "8.2.0", "8.3.11" });
            vm.SelectedVersion.Should().Be("8.3.11");
            vm.HasIni.Should().BeTrue();
            vm.Items.Should().HaveCount(3); // curl(启) / php_mbstring(禁) / opcache(禁)
            vm.Items.Single(i => i.Name == "curl").Enabled.Should().BeTrue();
            vm.Items.Single(i => i.Name == "php_mbstring").Enabled.Should().BeFalse();
            vm.Items.Single(i => i.Name == "opcache").Kind.Should().Be(PhpExtensionKind.ZendExtension);
        }
        finally { DeleteRoot(root); }
    }

    [Fact(DisplayName = "Refresh：Windows 布局（php.ini 在安装根、无 etc/）也能加载")]
    public async Task Refresh_WindowsLayout_RootIni()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-phpext-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "modules", "php", "8.3.37");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "php.ini"), IniContent);
        var store = new StubStore
        {
            Entries =
            [
                new PackageIndexEntry
                {
                    Identity = new PackageIdentity
                    {
                        App = Php, Os = FlyEnv.Core.Platform.PlatformId.Windows, Arch = "x64", Version = "8.3.37",
                    },
                    State = PackageState.Installed,
                    ExtractDir = dir,
                    ZipPath = string.Empty,
                    Url = string.Empty,
                },
            ],
        };
        try
        {
            var vm = new PhpExtensionViewModel(store, Php);
            await vm.RefreshCommand.ExecuteAsync(null);

            vm.HasIni.Should().BeTrue();
            vm.Items.Should().HaveCount(3, "根目录 php.ini 才是 php-cgi 实际读取的那份");
        }
        finally { DeleteRoot(root); }
    }

    [Fact(DisplayName = "Refresh：无已装版本 → 空态提示 + 无 ini")]
    public async Task Refresh_NoInstalled_ShowsEmpty()
    {
        var store = new StubStore();
        var vm = new PhpExtensionViewModel(store, Php);
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.HasIni.Should().BeFalse();
        vm.Items.Should().BeEmpty();
        vm.StatusText.Should().NotBeNullOrEmpty();
    }

    [Fact(DisplayName = "切换并保存：禁用 curl → 落盘为注释行；启用 mbstring → 落盘去注释")]
    public async Task ToggleAndSave_WritesIni()
    {
        var (store, iniPath, root) = CreateInstalled("8.3.11");
        try
        {
            var vm = new PhpExtensionViewModel(store, Php);
            await vm.RefreshCommand.ExecuteAsync(null);

            // 禁用 curl
            var curl = vm.Items.Single(i => i.Name == "curl");
            vm.ToggleCommand.Execute(curl);
            vm.PendingChanges.Should().Be(1);
            vm.Items.Single(i => i.Name == "curl").Enabled.Should().BeFalse();

            // 启用 mbstring（先禁用后启用顺序独立）
            var mb = vm.Items.Single(i => i.Name == "php_mbstring");
            vm.ToggleCommand.Execute(mb);
            vm.PendingChanges.Should().Be(2);
            vm.Items.Single(i => i.Name == "php_mbstring").Enabled.Should().BeTrue();
            vm.CanSave.Should().BeTrue();

            await vm.SaveCommand.ExecuteAsync(null);
            vm.PendingChanges.Should().Be(0);

            var saved = await File.ReadAllTextAsync(iniPath);
            var lines = saved.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            lines.Should().Contain(";extension=curl");
            lines.Should().NotContain("extension=curl");
            lines.Should().Contain("extension=php_mbstring.dll");
            // 其它行原样保留
            lines.Should().Contain("extension_dir=\"ext\"");
            lines.Should().Contain("max_execution_time=30");
        }
        finally { DeleteRoot(root); }
    }

    [Fact(DisplayName = "切换版本 → 重载该版本 ini（令牌防旧响应）")]
    public async Task SwitchVersion_ReloadsCorrespondingIni()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-phpext-" + Guid.NewGuid().ToString("N"));
        try
        {
            var v82 = Path.Combine(root, "modules", "php", "8.2.0");
            var v83 = Path.Combine(root, "modules", "php", "8.3.11");
            Directory.CreateDirectory(Path.Combine(v82, "etc"));
            Directory.CreateDirectory(Path.Combine(v83, "etc"));
            File.WriteAllText(Path.Combine(v82, "etc", "php.ini"), "extension=curl\n");
            File.WriteAllText(Path.Combine(v83, "etc", "php.ini"), ";extension=curl\nextension=redis.dll\n");

            var entries = new List<PackageIndexEntry>();
            foreach (var (dir, v) in new[] { (v82, "8.2.0"), (v83, "8.3.11") })
                entries.Add(new PackageIndexEntry
                {
                    Identity = new PackageIdentity { App = Php, Os = FlyEnv.Core.Platform.PlatformId.Windows, Arch = "x64", Version = v },
                    State = PackageState.Installed, ExtractDir = dir, ZipPath = string.Empty, Url = string.Empty,
                });
            var vm = new PhpExtensionViewModel(new StubStore { Entries = entries }, Php);
            await vm.RefreshCommand.ExecuteAsync(null);
            vm.Items.Single(i => i.Name == "redis").Enabled.Should().BeTrue();

            // 切到 8.2.0 → 仅 curl（启用）；redis 消失
            vm.SelectedVersion = "8.2.0";
            await Task.Delay(150); // 等待异步重载
            vm.Items.Should().ContainSingle(i => i.Name == "curl");
            vm.Items.Single(i => i.Name == "curl").Enabled.Should().BeTrue();
            vm.Items.Should().NotContain(i => i.Name == "redis");
        }
        finally { DeleteRoot(root); }
    }
}
