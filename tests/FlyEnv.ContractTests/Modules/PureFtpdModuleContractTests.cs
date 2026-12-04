using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.PureFtpd;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// PureFtpd 模块契约测试（P2 M3 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class PureFtpdModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "PureFtpd Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("PureFtpd", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "pure-ftpd 1.0.51", "1.0.51");
    }

    [Fact(DisplayName = "PureFtpd 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "pureftpd-1.0.51.zip",
            [("pure-ftpd", "pureftpd-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new PureFtpdModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "pureftpd-1.0.51");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("pureftpd-1.0.51", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "pureftpd", "pureftpd-1.0.51", "pure-ftpd")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "PureFtpd 配置定位：统一约定 pure-ftpd.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsPureFtpConf()
    {
        var module = new PureFtpdModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "pure-ftpd.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/pure-ftpd.conf");
    }

    [Fact(DisplayName = "PureFtpd 日志定位：统一约定 pureftpd.log")]
    public void GetLogFiles_ReturnsPureFtpLog()
    {
        var module = new PureFtpdModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "pureftpd.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/pureftpd.log");
    }
}