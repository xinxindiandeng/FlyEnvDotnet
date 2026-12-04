using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.TemporalCli;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Temporal CLI 模块契约测试（demo asideIndex 51，servicegovernance）。
/// </summary>
public class TemporalCliTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Temporal CLI Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("TemporalCli", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "temporal CLI version 1.25.0", "1.25.0");
    }

    [Fact(DisplayName = "Temporal CLI 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "temporalcli-1.25.0.zip",
            [("temporal", "temporal-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new TemporalCliModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "temporalcli-1.25.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("temporalcli-1.25.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "temporalcli", "temporalcli-1.25.0", "temporal")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Temporal CLI 配置定位：统一约定 etc/temporalcli.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new TemporalCliModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "temporalcli.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/temporalcli.env");
    }

    [Fact(DisplayName = "Temporal CLI 日志定位：统一约定 var/log/temporalcli.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new TemporalCliModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "temporalcli.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/temporalcli.log");
    }
}
