using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Hermes;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Hermes 模块契约测试（demo asideIndex 101，ai）。
/// </summary>
public class HermesTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Hermes Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Hermes", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "hermes 0.8.0", "0.8.0");
    }

    [Fact(DisplayName = "Hermes 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "hermes-0.8.0.zip",
            [("hermes", "hermes-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new HermesModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "hermes-0.8.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("hermes-0.8.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "hermes", "hermes-0.8.0", "hermes")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Hermes 配置定位：统一约定 etc/hermes.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new HermesModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "hermes.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/hermes.env");
    }

    [Fact(DisplayName = "Hermes 日志定位：统一约定 var/log/hermes.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new HermesModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "hermes.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/hermes.log");
    }
}
