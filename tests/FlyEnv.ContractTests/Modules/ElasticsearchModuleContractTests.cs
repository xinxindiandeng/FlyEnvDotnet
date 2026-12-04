using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Elasticsearch;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Elasticsearch 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class ElasticsearchModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Elasticsearch Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Elasticsearch", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Version: 8.15.0", "8.15.0");
    }

    [Fact(DisplayName = "Elasticsearch 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "elasticsearch-8.15.0.zip",
            [("bin/elasticsearch", "es-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ElasticsearchModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "elasticsearch-8.15.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("elasticsearch-8.15.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "elasticsearch", "elasticsearch-8.15.0", "bin/elasticsearch")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Elasticsearch 配置定位：统一约定 elasticsearch.yml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsEsYml()
    {
        var module = new ElasticsearchModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "elasticsearch.yml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/elasticsearch.yml");
    }

    [Fact(DisplayName = "Elasticsearch 日志定位：统一约定 elasticsearch.log")]
    public void GetLogFiles_ReturnsEsLog()
    {
        var module = new ElasticsearchModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "elasticsearch.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/elasticsearch.log");
    }
}
