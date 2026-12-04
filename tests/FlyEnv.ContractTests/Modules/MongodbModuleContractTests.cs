using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Mongodb;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Mongodb 模块契约测试（P2 M2 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志·连接）。
/// </summary>
public class MongodbModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Mongodb Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Mongodb", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "db version v7.0.14", "7.0.14");
    }

    [Fact(DisplayName = "Mongodb 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "mongodb-7.0.14.zip",
            [("bin/mongod", "mongod-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new MongodbModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "mongodb-7.0.14");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("mongodb-7.0.14", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "mongodb", "mongodb-7.0.14", "bin/mongod")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Mongodb 配置定位：mongod.conf")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new MongodbModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "mongod.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "mongod.conf");
    }

    [Fact(DisplayName = "Mongodb 日志定位：mongod.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new MongodbModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "mongod.log"));
    }

    [Fact(DisplayName = "Mongodb 连接信息：端口/用户/库正确，连接字符串不含明文密码")]
    public void GetConnectionInfo_ExposesDefaultsWithoutPassword()
    {
        var module = new MongodbModule(null!, new StubPlatformInfo(PlatformId.Windows));
        var info = module.GetConnectionInfo(new SoftInstalled());

        info.Port.Should().Be(27017);
        info.Username.Should().Be("root");
        info.Database.Should().Be("admin");
        info.ConnectionString.Should().NotContainAny(new[] { "password", "pwd", "pass" }, "连接字符串不得含明文密码（安全编码 §9）");
    }
}
