using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.MeiliSearch;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// MeiliSearch 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class MeiliSearchModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "MeiliSearch Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("MeiliSearch", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "v1.8.0", "1.8.0");
    }

    [Fact(DisplayName = "MeiliSearch 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "meilisearch-1.8.0.zip",
            [("meilisearch", "meilisearch-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new MeiliSearchModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "meilisearch-1.8.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("meilisearch-1.8.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "meilisearch", "meilisearch-1.8.0", "meilisearch")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "MeiliSearch 配置定位：统一约定 meilisearch.toml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsMeiliToml()
    {
        var module = new MeiliSearchModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "meilisearch.toml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/meilisearch.toml");
    }

    [Fact(DisplayName = "MeiliSearch 日志定位：统一约定 meilisearch.log")]
    public void GetLogFiles_ReturnsMeiliLog()
    {
        var module = new MeiliSearchModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "meilisearch.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/meilisearch.log");
    }
}
