using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.ClickHouse;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// ClickHouse 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class ClickHouseModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "ClickHouse Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("ClickHouse", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "ClickHouse 24.8.1.3366", "24.8.1");
    }

    [Fact(DisplayName = "ClickHouse 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "clickhouse-24.8.1.zip",
            [("clickhouse", "clickhouse-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ClickHouseModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "clickhouse-24.8.1");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("clickhouse-24.8.1", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "clickhouse", "clickhouse-24.8.1", "clickhouse")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "ClickHouse 配置定位：主配置 config.xml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfigXml()
    {
        var module = new ClickHouseModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "config.xml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "config.xml");
    }

    [Fact(DisplayName = "ClickHouse 日志定位：logs/clickhouse-server.log")]
    public void GetLogFiles_ReturnsServerLog()
    {
        var module = new ClickHouseModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "logs", "clickhouse-server.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "logs/clickhouse-server.log");
    }

    [Fact(DisplayName = "ClickHouse 连接信息：原生 9000 / default 用户")]
    public void GetConnectionInfo_ReturnsNativePort()
    {
        var module = new ClickHouseModule(null!, new StubPlatformInfo(PlatformId.Windows));

        var conn = module.GetConnectionInfo(new SoftInstalled { InstallPath = "/opt/flyenv/install" });

        conn.Host.Should().Be("127.0.0.1");
        conn.Port.Should().Be(9000);
        conn.Username.Should().Be("default");
        conn.Database.Should().Be("default");
        conn.ConnectionString.Should().Contain("port=9000").And.Contain("user=default");
    }
}
