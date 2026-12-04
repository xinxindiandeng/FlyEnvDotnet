using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.FrankenPHP;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// FrankenPHP 模块契约测试（P2 M3 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class FrankenPhpModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "FrankenPHP Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("FrankenPHP", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "v1.2.5", "1.2.5");
    }

    [Fact(DisplayName = "FrankenPHP 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "frankenphp-1.2.5.zip",
            [("frankenphp", "frankenphp-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new FrankenPhpModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "frankenphp-1.2.5");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("frankenphp-1.2.5", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "frankenphp", "frankenphp-1.2.5", "frankenphp")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "FrankenPHP 配置定位：主配置 Caddyfile")]
    public void GetConfigFiles_ReturnsCaddyfile()
    {
        var module = new FrankenPhpModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "Caddyfile"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "Caddyfile");
    }

    [Fact(DisplayName = "FrankenPHP 日志定位：frankenphp.log")]
    public void GetLogFiles_ReturnsFrankenLog()
    {
        var module = new FrankenPhpModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "frankenphp.log"));
    }
}
