using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.CliproxyApi;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// CliproxyAPI 模块契约测试（demo asideIndex 1，ai）。
/// </summary>
public class CliproxyApiTests : ModuleContractTestBase
{
    [Fact(DisplayName = "CliproxyAPI Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("CliproxyApi", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "cliproxyapi 1.2.0", "1.2.0");
    }

    [Fact(DisplayName = "CliproxyAPI 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "cliproxyapi-1.2.0.zip",
            [("cliproxyapi", "cliproxyapi-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new CliproxyApiModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "cliproxyapi-1.2.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("cliproxyapi-1.2.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "cliproxyapi", "cliproxyapi-1.2.0", "cliproxyapi")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "CliproxyAPI 配置定位：统一约定 etc/cliproxyapi.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new CliproxyApiModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "cliproxyapi.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/cliproxyapi.env");
    }

    [Fact(DisplayName = "CliproxyAPI 日志定位：统一约定 var/log/cliproxyapi.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new CliproxyApiModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "cliproxyapi.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/cliproxyapi.log");
    }
}
