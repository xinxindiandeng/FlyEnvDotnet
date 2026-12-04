using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Emqx;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// EMQX 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class EmqxModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "EMQX Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Emqx", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "5.8.0", "5.8.0");
    }

    [Fact(DisplayName = "EMQX 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "emqx-5.8.0.zip",
            [("bin/emqx", "emqx-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new EmqxModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "emqx-5.8.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("emqx-5.8.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "emqx", "emqx-5.8.0", "bin/emqx")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "EMQX 配置定位：统一约定 emqx.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsEmqxConf()
    {
        var module = new EmqxModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "emqx.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/emqx.conf");
    }

    [Fact(DisplayName = "EMQX 日志定位：统一约定 emqx.log")]
    public void GetLogFiles_ReturnsEmqxLog()
    {
        var module = new EmqxModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "emqx.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/emqx.log");
    }
}
