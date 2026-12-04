using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Php;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// PHP 模块契约测试（P2 M1 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class PhpModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "PHP Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Php", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // php -n -v 输出：PHP 8.3.11 (cli)
        AssertProbeRegex(profile, "PHP 8.3.11 (cli)", "8.3.11");
    }

    [Fact(DisplayName = "PHP 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "php-8.3.11.zip",
            [("php.exe", "php-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new PhpModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "php-8.3.11");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("php-8.3.11", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "php", "php-8.3.11", "php.exe")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "PHP 配置定位：主配置 php.ini，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsPhpIni()
    {
        var module = new PhpModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "php.ini"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/php.ini");
    }

    [Fact(DisplayName = "PHP 日志定位：php-fpm/fpm-access 双日志")]
    public void GetLogFiles_ReturnsFpmLogs()
    {
        var module = new PhpModule(null!, new StubPlatformInfo(PlatformId.Windows));
        const string root = "/opt/flyenv/install";

        var logs = module.GetLogFiles(new SoftInstalled { InstallPath = root });
        logs.Select(f => f.Path).Should().BeEquivalentTo(new[]
        {
            Path.Combine(root, "var", "log", "php-fpm.log"),
            Path.Combine(root, "var", "log", "fpm-access.log"),
        });
        logs.Should().OnlyContain(f => f.Kind == "log");
    }
}
