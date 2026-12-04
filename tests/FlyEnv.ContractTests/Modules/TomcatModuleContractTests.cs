using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Tomcat;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Tomcat 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class TomcatModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Tomcat Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Tomcat", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Server version: Apache Tomcat/10.1.28", "10.1.28");
    }

    [Fact(DisplayName = "Tomcat 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "tomcat-10.1.28.zip",
            [("bin/catalina.sh", "catalina-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new TomcatModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "tomcat-10.1.28");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("tomcat-10.1.28", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "tomcat", "tomcat-10.1.28", "bin/catalina.sh")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Tomcat 配置定位：统一约定 server.xml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsServerXml()
    {
        var module = new TomcatModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "server.xml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/server.xml");
    }

    [Fact(DisplayName = "Tomcat 日志定位：统一约定 tomcat.log")]
    public void GetLogFiles_ReturnsTomcatLog()
    {
        var module = new TomcatModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "tomcat.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/tomcat.log");
    }
}
