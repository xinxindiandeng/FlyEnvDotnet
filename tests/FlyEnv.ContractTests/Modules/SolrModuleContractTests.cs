using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Solr;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Solr 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class SolrModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Solr Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Solr", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "9.6.0", "9.6.0");
    }

    [Fact(DisplayName = "Solr 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "solr-9.6.0.zip",
            [("bin/solr", "solr-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new SolrModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "solr-9.6.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("solr-9.6.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "solr", "solr-9.6.0", "bin/solr")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Solr 配置定位：统一约定 solr.xml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsSolrXml()
    {
        var module = new SolrModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "solr.xml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/solr.xml");
    }

    [Fact(DisplayName = "Solr 日志定位：统一约定 solr.log")]
    public void GetLogFiles_ReturnsSolrLog()
    {
        var module = new SolrModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "solr.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/solr.log");
    }
}
