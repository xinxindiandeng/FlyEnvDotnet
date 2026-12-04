using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Podman;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Podman 模块契约测试（P2 M3 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class PodmanModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Podman Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Podman", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "podman version 4.9.4", "4.9.4");
    }

    [Fact(DisplayName = "Podman 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "podman-4.9.4.zip",
            [("podman", "podman-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new PodmanModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "podman-4.9.4");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("podman-4.9.4", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "podman", "podman-4.9.4", "podman")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Podman 配置定位：统一约定 podman.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsPodmanConf()
    {
        var module = new PodmanModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "podman.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/podman.conf");
    }

    [Fact(DisplayName = "Podman 日志定位：统一约定 podman.log")]
    public void GetLogFiles_ReturnsPodmanLog()
    {
        var module = new PodmanModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "podman.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/podman.log");
    }
}