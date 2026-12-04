using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Rustfs;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// RustFS 模块契约测试（demo asideIndex 5，objectStorage）。
/// </summary>
public class RustfsModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "RustFS Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Rustfs", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "rustfs version 1.0.0", "1.0.0");
    }

    [Fact(DisplayName = "RustFS 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "rustfs-1.0.0.zip",
            [("rustfs", "rustfs-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new RustfsModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "rustfs-1.0.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("rustfs-1.0.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "rustfs", "rustfs-1.0.0", "rustfs")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "RustFS 配置定位：统一约定 etc/rustfs.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsRustfsEnv()
    {
        var module = new RustfsModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "rustfs.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/rustfs.env");
    }

    [Fact(DisplayName = "RustFS 日志定位：统一约定 var/log/rustfs.log")]
    public void GetLogFiles_ReturnsRustfsLog()
    {
        var module = new RustfsModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "rustfs.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/rustfs.log");
    }
}
