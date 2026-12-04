using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Mysql;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// MySQL 模块契约测试（P2 M1.2 / 验收清单 7）。
/// 断言：Profile 解析合法且三平台节齐备 / probe 正则命中（mysqld --version 输出）/
/// binLayout 位于安装根 / 离线全链路 / 通用全链路（配置·日志定位 + 数据库连接信息）。
/// </summary>
public class MysqlModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "MySQL Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Mysql", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // mysqld --version 输出：mysqld  Ver 8.0.40 for Linux on x86_64 (MySQL Community Server)
        AssertProbeRegex(profile, "mysqld  Ver 8.0.40 for Linux on x86_64 (MySQL Community Server)", "8.0.40");
    }

    [Fact(DisplayName = "MySQL 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "mysql-8.0.40.zip",
            [("bin/mysqld", "mysqld-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new MysqlModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "mysql-8.0.40");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("mysql-8.0.40", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "mysql", "mysql-8.0.40", "bin", "mysqld")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Theory(DisplayName = "MySQL 配置定位：按版本前两位命名 my-{X}.{Y}.cnf，无版本=空")]
    [InlineData("8.0.40", "my-8.0.cnf")]
    [InlineData("5.7.44", "my-5.7.cnf")]
    public void GetConfigFiles_NamesByMajorMinor(string version, string expected)
    {
        var module = new MysqlModule(null!, new StubPlatformInfo(PlatformId.Windows));
        var installed = new SoftInstalled { InstallPath = "/opt/flyenv/install", Version = new VersionId(version) };

        module.GetConfigFiles(installed).Should().ContainSingle(f =>
            f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", expected));

        module.GetConfigFiles(null).Should().BeEmpty("无版本无法确定配置文件名");
    }

    [Fact(DisplayName = "MySQL 日志定位：error/slow 双日志")]
    public void GetLogFiles_ReturnsErrorAndSlow()
    {
        var module = new MysqlModule(null!, new StubPlatformInfo(PlatformId.Windows));
        const string root = "/opt/flyenv/install";

        var logs = module.GetLogFiles(new SoftInstalled { InstallPath = root });
        logs.Select(f => f.Path).Should().BeEquivalentTo(new[]
        {
            Path.Combine(root, "error.log"),
            Path.Combine(root, "slow.log"),
        });
        logs.Should().OnlyContain(f => f.Kind == "log");
    }

    [Fact(DisplayName = "MySQL 连接信息：端口/用户/库正确，连接字符串不含明文密码")]
    public void GetConnectionInfo_ExposesDefaultsWithoutPassword()
    {
        var module = new MysqlModule(null!, new StubPlatformInfo(PlatformId.Windows));
        var info = module.GetConnectionInfo(new SoftInstalled { InstallPath = "/opt/flyenv/install" });

        info.Port.Should().Be(3306);
        info.Username.Should().Be("root");
        info.Database.Should().Be("mysql");
        info.Host.Should().Be("127.0.0.1");
        info.ConnectionString.Should().NotContainAny(new[] { "password", "pwd", "pass" }, "连接字符串不得含明文密码（安全编码 §9）");
    }
}
