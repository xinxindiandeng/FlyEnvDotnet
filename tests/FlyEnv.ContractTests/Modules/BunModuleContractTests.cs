using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Bun;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Bun 模块契约测试（demo asideIndex 19，language）。
/// </summary>
public class BunModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Bun Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Bun", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "1.2.4", "1.2.4");
    }

    [Fact(DisplayName = "Bun 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "bun-1.2.4.zip",
            [("bun", "bun-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new BunModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "bun-1.2.4");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("bun-1.2.4", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "bun", "bun-1.2.4", "bun")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Bun 配置定位：统一约定 bunfig.toml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsBunfig()
    {
        var module = new BunModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "bunfig.toml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "bunfig.toml");
    }

    [Fact(DisplayName = "Bun 日志定位：统一约定 logs/bun.log")]
    public void GetLogFiles_ReturnsBunLog()
    {
        var module = new BunModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "logs", "bun.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "logs/bun.log");
    }
}
