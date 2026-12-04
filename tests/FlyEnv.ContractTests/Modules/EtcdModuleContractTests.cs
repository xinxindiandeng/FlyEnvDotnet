using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Etcd;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Etcd 模块契约测试（demo asideIndex 3，serviceGovernance）。
/// </summary>
public class EtcdModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Etcd Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Etcd", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "etcd Version: 3.5.16", "3.5.16");
    }

    [Fact(DisplayName = "Etcd 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "etcd-3.5.16.zip",
            [("etcd", "etcd-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new EtcdModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "etcd-3.5.16");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("etcd-3.5.16", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "etcd", "etcd-3.5.16", "etcd")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Etcd 配置定位：统一约定 etcd.conf.yml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsEtcdConf()
    {
        var module = new EtcdModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etcd.conf.yml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etcd.conf.yml");
    }

    [Fact(DisplayName = "Etcd 日志定位：统一约定 logs/etcd.log")]
    public void GetLogFiles_ReturnsEtcdLog()
    {
        var module = new EtcdModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "logs", "etcd.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "logs/etcd.log");
    }
}
