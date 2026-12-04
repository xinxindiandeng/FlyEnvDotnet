using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Neo4j;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Neo4j 模块契约测试（demo asideIndex 52，dataBaseServer）。
/// </summary>
public class Neo4jModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Neo4j Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Neo4j", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "neo4j 5.26.0", "5.26.0");
    }

    [Fact(DisplayName = "Neo4j 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "neo4j-5.26.0.zip",
            [("neo4j", "neo4j-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new Neo4jModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "neo4j-5.26.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("neo4j-5.26.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "neo4j", "neo4j-5.26.0", "neo4j")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Neo4j 配置定位：统一约定 conf/neo4j.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new Neo4jModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "conf", "neo4j.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "conf/neo4j.conf");
    }

    [Fact(DisplayName = "Neo4j 日志定位：统一约定 logs/neo4j.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new Neo4jModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "logs", "neo4j.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "logs/neo4j.log");
    }

    [Fact(DisplayName = "Neo4j 连接信息：Bolt 7687 / http 7474")]
    public void GetConnectionInfo_ReturnsConnection()
    {
        var module = new Neo4jModule(null!, new StubPlatformInfo(PlatformId.Windows));

        var conn = module.GetConnectionInfo(new SoftInstalled { InstallPath = "/opt/flyenv/install" });

        conn.Host.Should().Be("127.0.0.1");
        conn.Port.Should().Be(7687);
        conn.ConnectionString.Should().Contain("7474");
    }
}
