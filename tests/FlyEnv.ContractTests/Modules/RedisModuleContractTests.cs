using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Redis;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Redis 模块契约测试（P2 M1 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class RedisModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Redis Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Redis", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // redis-server -v 输出：Redis server v=7.4.0
        AssertProbeRegex(profile, "Redis server v=7.4.0", "7.4.0");
    }

    [Fact(DisplayName = "Redis 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "redis-7.4.0.zip",
            [("bin/redis-server", "redis-server-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new RedisModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "redis-7.4.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("redis-7.4.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "redis", "redis-7.4.0", "bin", "redis-server")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Theory(DisplayName = "Redis 配置定位：按主版本命名 redis-{X}.conf，无版本=空")]
    [InlineData("7.4.0", "redis-7.conf")]
    [InlineData("6.2.14", "redis-6.conf")]
    public void GetConfigFiles_NamesByMajor(string version, string expected)
    {
        var module = new RedisModule(null!, new StubPlatformInfo(PlatformId.Windows));
        var installed = new SoftInstalled { InstallPath = "/opt/flyenv/install", Version = new VersionId(version) };

        module.GetConfigFiles(installed).Should().ContainSingle(f =>
            f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", expected));

        module.GetConfigFiles(null).Should().BeEmpty("无版本无法确定配置文件名");
    }

    [Fact(DisplayName = "Redis 日志定位：按主版本命名 redis-{X}.log")]
    public void GetLogFiles_NamesByMajor()
    {
        var module = new RedisModule(null!, new StubPlatformInfo(PlatformId.Windows));
        var installed = new SoftInstalled { InstallPath = "/opt/flyenv/install", Version = new VersionId("7.4.0") };

        module.GetLogFiles(installed).Should().ContainSingle(f =>
            f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "redis-7.log"));

        module.GetLogFiles(null).Should().BeEmpty();
    }
}
