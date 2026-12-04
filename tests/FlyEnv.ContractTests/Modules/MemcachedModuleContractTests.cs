using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Memcached;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Memcached 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class MemcachedModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Memcached Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Memcached", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "memcached 1.6.29", "1.6.29");
    }

    [Fact(DisplayName = "Memcached 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "memcached-1.6.29.zip",
            [("memcached", "memcached-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new MemcachedModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "memcached-1.6.29");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("memcached-1.6.29", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "memcached", "memcached-1.6.29", "memcached")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Memcached 配置定位：统一约定 memcached.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsMemcachedConf()
    {
        var module = new MemcachedModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "memcached.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/memcached.conf");
    }

    [Fact(DisplayName = "Memcached 日志定位：统一约定 memcached.log")]
    public void GetLogFiles_ReturnsMemcachedLog()
    {
        var module = new MemcachedModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "memcached.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/memcached.log");
    }
}
