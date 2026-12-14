using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Qdrant;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Qdrant 模块契约测试（demo asideIndex 13，dataBaseServer；实现 IDatabaseModule）。
/// </summary>
public class QdrantModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Qdrant Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Qdrant", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Qdrant 1.12.1", "1.12.1");
    }

    [Fact(DisplayName = "Qdrant 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "qdrant-1.12.1.zip",
            [("qdrant", "qdrant-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new QdrantModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "qdrant-1.12.1");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("qdrant-1.12.1", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "qdrant", "qdrant-1.12.1", "qdrant")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Qdrant 配置定位：统一约定 config/config.yaml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsQdrantYaml()
    {
        var module = new QdrantModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "config", "config.yaml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "config/config.yaml");
    }

    [Fact(DisplayName = "Qdrant 连接信息：HTTP 6333 / gRPC 6334")]
    public void GetConnectionInfo_ReturnsHttpPorts()
    {
        var module = new QdrantModule(null!, new StubPlatformInfo(PlatformId.Windows));

        var conn = module.GetConnectionInfo(new SoftInstalled { InstallPath = "/opt/flyenv/install" });

        conn.Host.Should().Be("127.0.0.1");
        conn.Port.Should().Be(6333);
        conn.ConnectionString.Should().Contain("6334");
    }

    [Fact(DisplayName = "Qdrant 日志定位：统一约定 logs/qdrant.log，无版本=模板相对路径")]
    public void GetLogFiles_ReturnsQdrantLog()
    {
        var module = new QdrantModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "logs", "qdrant.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "logs/qdrant.log");
    }
}
