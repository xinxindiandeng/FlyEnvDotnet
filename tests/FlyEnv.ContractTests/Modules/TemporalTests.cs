using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Temporal;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Temporal 模块契约测试（demo asideIndex 50，servicegovernance）。
/// </summary>
public class TemporalTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Temporal Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Temporal", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "temporal server 1.25.0", "1.25.0");
    }

    [Fact(DisplayName = "Temporal 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "temporal-1.25.0.zip",
            [("temporal", "temporal-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new TemporalModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "temporal-1.25.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("temporal-1.25.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "temporal", "temporal-1.25.0", "temporal")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Temporal 配置定位：统一约定 etc/temporal.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new TemporalModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "temporal.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/temporal.env");
    }

    [Fact(DisplayName = "Temporal 日志定位：统一约定 var/log/temporal.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new TemporalModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "temporal.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/temporal.log");
    }
}
