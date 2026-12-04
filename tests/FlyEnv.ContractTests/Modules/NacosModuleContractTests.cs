using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Nacos;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Nacos 模块契约测试（P2 M3 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class NacosModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Nacos Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Nacos", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Nacos 2.3.2", "2.3.2");
    }

    [Fact(DisplayName = "Nacos 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "nacos-2.3.2.zip",
            [("bin/startup.sh", "nacos-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new NacosModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "nacos-2.3.2");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("nacos-2.3.2", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "nacos", "nacos-2.3.2", "bin/startup.sh")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Nacos 配置定位：统一约定 nacos.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsNacosConf()
    {
        var module = new NacosModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "nacos.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/nacos.conf");
    }

    [Fact(DisplayName = "Nacos 日志定位：统一约定 nacos.log")]
    public void GetLogFiles_ReturnsNacosLog()
    {
        var module = new NacosModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "nacos.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/nacos.log");
    }
}