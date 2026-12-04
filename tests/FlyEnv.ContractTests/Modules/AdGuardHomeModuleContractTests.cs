using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.AdGuardHome;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// AdGuardHome 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class AdGuardHomeModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "AdGuardHome Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("AdGuardHome", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "v0.107.52", "0.107.52");
    }

    [Fact(DisplayName = "AdGuardHome 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "adguardhome-0.107.52.zip",
            [("AdGuardHome", "adguard-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new AdGuardHomeModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "adguardhome-0.107.52");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("adguardhome-0.107.52", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "adguardhome", "adguardhome-0.107.52", "AdGuardHome")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "AdGuardHome 配置定位：统一约定 AdGuardHome.yaml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsYaml()
    {
        var module = new AdGuardHomeModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "AdGuardHome.yaml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/AdGuardHome.yaml");
    }

    [Fact(DisplayName = "AdGuardHome 日志定位：统一约定 adguardhome.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new AdGuardHomeModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "adguardhome.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/adguardhome.log");
    }
}
