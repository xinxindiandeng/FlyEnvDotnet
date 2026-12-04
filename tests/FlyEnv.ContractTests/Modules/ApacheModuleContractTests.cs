using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Apache;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Apache 模块契约测试（P2 M1 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / probe 正则命中 / binLayout 位于安装根 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class ApacheModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Apache Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Apache", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // httpd -v 输出：Server version: Apache/2.4.62
        AssertProbeRegex(profile, "Server version: Apache/2.4.62", "2.4.62");
    }

    [Fact(DisplayName = "Apache 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "apache-2.4.62.zip",
            [("bin/httpd", "httpd-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ApacheModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "apache-2.4.62");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("apache-2.4.62", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "apache", "apache-2.4.62", "bin", "httpd")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Theory(DisplayName = "Apache 配置定位：Windows=conf/httpd.conf，Unix=common/conf/httpd.conf")]
    [InlineData(PlatformId.Windows, "conf/httpd.conf")]
    [InlineData(PlatformId.Linux, "common/conf/httpd.conf")]
    [InlineData(PlatformId.MacOS, "common/conf/httpd.conf")]
    public void GetConfigFiles_LocalizesByPlatform(PlatformId os, string rel)
    {
        var module = new ApacheModule(null!, new StubPlatformInfo(os));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", rel.Replace('/', Path.DirectorySeparatorChar)));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == rel);
    }

    [Theory(DisplayName = "Apache 日志定位：error/access 双日志，Windows=logs，Unix=common/logs")]
    [InlineData(PlatformId.Windows, "logs")]
    [InlineData(PlatformId.Linux, "common/logs")]
    [InlineData(PlatformId.MacOS, "common/logs")]
    public void GetLogFiles_LocalizesByPlatform(PlatformId os, string logDir)
    {
        var module = new ApacheModule(null!, new StubPlatformInfo(os));
        const string root = "/opt/flyenv/install";

        var logs = module.GetLogFiles(new SoftInstalled { InstallPath = root });
        logs.Select(f => f.Path).Should().BeEquivalentTo(new[]
        {
            Path.Combine(root, $"{logDir}/error_log".Replace('/', Path.DirectorySeparatorChar)),
            Path.Combine(root, $"{logDir}/access_log".Replace('/', Path.DirectorySeparatorChar)),
        });
        logs.Should().OnlyContain(f => f.Kind == "log");
    }
}
