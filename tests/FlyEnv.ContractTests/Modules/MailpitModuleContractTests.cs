using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Mailpit;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Mailpit 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class MailpitModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Mailpit Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Mailpit", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "v1.21.0", "1.21.0");
    }

    [Fact(DisplayName = "Mailpit 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "mailpit-1.21.0.zip",
            [("mailpit", "mailpit-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new MailpitModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "mailpit-1.21.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("mailpit-1.21.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "mailpit", "mailpit-1.21.0", "mailpit")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Mailpit 配置定位：统一约定 mailpit.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsMailpitConf()
    {
        var module = new MailpitModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "mailpit.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/mailpit.conf");
    }

    [Fact(DisplayName = "Mailpit 日志定位：统一约定 mailpit.log")]
    public void GetLogFiles_ReturnsMailpitLog()
    {
        var module = new MailpitModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "mailpit.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/mailpit.log");
    }
}
