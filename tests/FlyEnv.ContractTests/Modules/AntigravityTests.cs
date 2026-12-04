using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Antigravity;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Antigravity 模块契约测试（demo asideIndex 106，aicoding）。
/// </summary>
public class AntigravityTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Antigravity Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Antigravity", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Antigravity 1.0.5", "1.0.5");
    }

    [Fact(DisplayName = "Antigravity 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "antigravity-1.0.5.zip",
            [("antigravity", "antigravity-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new AntigravityModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "antigravity-1.0.5");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("antigravity-1.0.5", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "antigravity", "antigravity-1.0.5", "antigravity")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Antigravity 配置定位：统一约定 etc/antigravity.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new AntigravityModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "antigravity.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/antigravity.env");
    }

    [Fact(DisplayName = "Antigravity 日志定位：统一约定 var/log/antigravity.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new AntigravityModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "antigravity.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/antigravity.log");
    }
}
