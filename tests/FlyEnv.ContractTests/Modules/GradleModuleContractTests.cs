using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Gradle;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Gradle 模块契约测试（demo asideIndex 19，language）。
/// </summary>
public class GradleModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Gradle Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Gradle", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Gradle 8.10.2", "8.10.2");
    }

    [Fact(DisplayName = "Gradle 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "gradle-8.10.2.zip",
            [("gradle", "gradle-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new GradleModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "gradle-8.10.2");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("gradle-8.10.2", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "gradle", "gradle-8.10.2", "gradle")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Gradle 配置定位：统一约定 etc/gradle.properties，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsGradleProperties()
    {
        var module = new GradleModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "gradle.properties"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/gradle.properties");
    }

    [Fact(DisplayName = "Gradle 日志定位：统一约定 var/log/gradle.log")]
    public void GetLogFiles_ReturnsGradleLog()
    {
        var module = new GradleModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "gradle.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/gradle.log");
    }
}
