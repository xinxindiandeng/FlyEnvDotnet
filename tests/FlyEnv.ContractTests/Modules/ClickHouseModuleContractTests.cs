using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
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
}
