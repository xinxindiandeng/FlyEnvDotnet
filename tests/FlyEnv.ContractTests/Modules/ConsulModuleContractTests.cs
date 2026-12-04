using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Consul;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Consul 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class ConsulModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Consul Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Consul", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "v1.19.1", "1.19.1");
    }

    [Fact(DisplayName = "Consul 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "consul-1.19.1.zip",
            [("consul", "consul-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ConsulModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "consul-1.19.1");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("consul-1.19.1", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "consul", "consul-1.19.1", "consul")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Consul 配置定位：统一约定 consul.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConsulConf()
    {
        var module = new ConsulModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "consul.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/consul.conf");
    }

    [Fact(DisplayName = "Consul 日志定位：统一约定 consul.log")]
    public void GetLogFiles_ReturnsConsulLog()
    {
        var module = new ConsulModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "consul.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/consul.log");
    }
}
