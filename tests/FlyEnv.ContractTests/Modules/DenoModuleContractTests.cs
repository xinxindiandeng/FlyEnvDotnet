using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Deno;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Deno 模块契约测试（demo asideIndex 19，language）。
/// </summary>
public class DenoModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Deno Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Deno", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "deno 2.1.4 (release)", "2.1.4");
    }

    [Fact(DisplayName = "Deno 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "deno-2.1.4.zip",
            [("deno", "deno-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new DenoModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "deno-2.1.4");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("deno-2.1.4", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "deno", "deno-2.1.4", "deno")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Deno 配置定位：统一约定 deno.json，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsDenoJson()
    {
        var module = new DenoModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "deno.json"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "deno.json");
    }

    [Fact(DisplayName = "Deno 日志定位：统一约定 logs/deno.log")]
    public void GetLogFiles_ReturnsDenoLog()
    {
        var module = new DenoModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "logs", "deno.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "logs/deno.log");
    }
}
