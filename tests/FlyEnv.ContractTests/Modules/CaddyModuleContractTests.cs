using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Caddy;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Caddy 模块契约测试（P2 M1 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class CaddyModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Caddy Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Caddy", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // caddy version 输出：v2.8.4
        AssertProbeRegex(profile, "v2.8.4", "2.8.4");
    }

    [Fact(DisplayName = "Caddy 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "caddy-2.8.4.zip",
            [("caddy", "caddy-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new CaddyModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "caddy-2.8.4");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("caddy-2.8.4", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "caddy", "caddy-2.8.4", "caddy")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Caddy 配置定位：主配置 Caddyfile")]
    public void GetConfigFiles_ReturnsCaddyfile()
    {
        var module = new CaddyModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "Caddyfile"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "Caddyfile");
    }

    [Fact(DisplayName = "Caddy 日志定位：caddy.log")]
    public void GetLogFiles_ReturnsCaddyLog()
    {
        var module = new CaddyModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "caddy.log"));
    }
}
