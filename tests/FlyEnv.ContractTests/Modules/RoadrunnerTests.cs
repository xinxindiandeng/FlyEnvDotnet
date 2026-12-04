using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.RoadRunner;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// RoadRunner 模块契约测试（demo asideIndex 7，language）。
/// </summary>
public class RoadrunnerTests : ModuleContractTestBase
{
    [Fact(DisplayName = "RoadRunner Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("RoadRunner", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "roadrunner version 2024.3.1", "2024.3.1");
    }

    [Fact(DisplayName = "RoadRunner 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "roadrunner-2024.3.1.zip",
            [("roadrunner", "roadrunner-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new RoadRunnerModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "roadrunner-2024.3.1");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("roadrunner-2024.3.1", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "roadrunner", "roadrunner-2024.3.1", "roadrunner")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "RoadRunner 配置定位：统一约定 etc/roadrunner.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new RoadRunnerModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "roadrunner.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/roadrunner.env");
    }

    [Fact(DisplayName = "RoadRunner 日志定位：统一约定 var/log/roadrunner.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new RoadRunnerModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "roadrunner.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/roadrunner.log");
    }
}
