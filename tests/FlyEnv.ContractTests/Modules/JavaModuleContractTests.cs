using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Java;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Java 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class JavaModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Java Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Java", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "\"17.0.12\"", "17.0.12");
    }

    [Fact(DisplayName = "Java 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "java-17.0.12.zip",
            [("bin/java", "java-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new JavaModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "java-17.0.12");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("java-17.0.12", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "java", "java-17.0.12", "bin/java")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Java 配置定位：统一约定 java.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsJavaConf()
    {
        var module = new JavaModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "java.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/java.conf");
    }

    [Fact(DisplayName = "Java 日志定位：统一约定 java.log")]
    public void GetLogFiles_ReturnsJavaLog()
    {
        var module = new JavaModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "java.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/java.log");
    }
}
