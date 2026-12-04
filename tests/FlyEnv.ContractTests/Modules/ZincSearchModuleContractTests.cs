using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.ZincSearch;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// ZincSearch 模块契约测试（demo asideIndex 4，searchEngine）。
/// </summary>
public class ZincSearchModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "ZincSearch Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("ZincSearch", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "zinc 0.3.1", "0.3.1");
    }

    [Fact(DisplayName = "ZincSearch 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "zincsearch-0.3.1.zip",
            [("zinc", "zinc-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ZincSearchModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "zincsearch-0.3.1");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("zincsearch-0.3.1", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "zincsearch", "zincsearch-0.3.1", "zinc")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "ZincSearch 配置定位：统一约定 etc/zinc.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new ZincSearchModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "zinc.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/zinc.env");
    }

    [Fact(DisplayName = "ZincSearch 日志定位：统一约定 var/log/zinc.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new ZincSearchModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "zinc.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/zinc.log");
    }
}
