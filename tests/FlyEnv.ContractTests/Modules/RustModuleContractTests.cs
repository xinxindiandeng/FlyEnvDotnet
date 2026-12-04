using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Rust;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Rust 模块契约测试（demo asideIndex 19，language）。
/// </summary>
public class RustModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Rust Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Rust", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "rustc 1.83.0 (stable)", "1.83.0");
    }

    [Fact(DisplayName = "Rust 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "rust-1.83.0.zip",
            [("rustc", "rustc-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new RustModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "rust-1.83.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("rust-1.83.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "rust", "rust-1.83.0", "rustc")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Rust 配置定位：统一约定 etc/rust.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsRustEnv()
    {
        var module = new RustModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "rust.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/rust.env");
    }

    [Fact(DisplayName = "Rust 日志定位：统一约定 var/log/rust.log")]
    public void GetLogFiles_ReturnsRustLog()
    {
        var module = new RustModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "rust.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/rust.log");
    }
}
