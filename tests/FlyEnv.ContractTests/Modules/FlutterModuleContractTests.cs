using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Flutter;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Flutter 模块契约测试（demo asideIndex 20，language）。
/// </summary>
public class FlutterModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Flutter Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Flutter", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Flutter 3.24.0", "3.24.0");
    }

    [Fact(DisplayName = "Flutter 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "flutter-3.24.0.zip",
            [("flutter", "flutter-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new FlutterModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "flutter-3.24.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("flutter-3.24.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "flutter", "flutter-3.24.0", "flutter")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Flutter 配置定位：统一约定 etc/flutter.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsFlutterEnv()
    {
        var module = new FlutterModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "flutter.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/flutter.env");
    }

    [Fact(DisplayName = "Flutter 日志定位：统一约定 var/log/flutter.log")]
    public void GetLogFiles_ReturnsFlutterLog()
    {
        var module = new FlutterModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "flutter.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/flutter.log");
    }
}
