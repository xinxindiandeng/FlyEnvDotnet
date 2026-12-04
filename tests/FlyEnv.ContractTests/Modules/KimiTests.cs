using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Kimi;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Kimi CLI 模块契约测试（demo asideIndex 102，aicoding）。
/// </summary>
public class KimiTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Kimi CLI Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Kimi", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "kimi 0.3.1", "0.3.1");
    }

    [Fact(DisplayName = "Kimi CLI 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "kimi-0.3.1.zip",
            [("kimi", "kimi-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new KimiModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "kimi-0.3.1");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("kimi-0.3.1", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "kimi", "kimi-0.3.1", "kimi")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Kimi CLI 配置定位：统一约定 etc/kimi.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new KimiModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "kimi.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/kimi.env");
    }

    [Fact(DisplayName = "Kimi CLI 日志定位：统一约定 var/log/kimi.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new KimiModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "kimi.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/kimi.log");
    }
}
