using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.MariaDB;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// MariaDB 模块契约测试（P2 M1 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志·连接）。
/// </summary>
public class MariaDbModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "MariaDB Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("MariaDB", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // mariadbd -V 输出：mariadbd  Ver 10.11.8 for Linux on x86_64
        AssertProbeRegex(profile, "mariadbd  Ver 10.11.8-MariaDB", "10.11.8");
    }

    [Fact(DisplayName = "MariaDB 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "mariadb-10.11.8.zip",
            [("bin/mariadbd", "mariadbd-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new MariaDbModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "mariadb-10.11.8");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("mariadb-10.11.8", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "mariadb", "mariadb-10.11.8", "bin", "mariadbd")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Theory(DisplayName = "MariaDB 配置定位：按版本前两位命名 my-{X}.{Y}.cnf，无版本=空")]
    [InlineData("10.11.8", "my-10.11.cnf")]
    [InlineData("11.4.2", "my-11.4.cnf")]
    public void GetConfigFiles_NamesByMajorMinor(string version, string expected)
    {
        var module = new MariaDbModule(null!, new StubPlatformInfo(PlatformId.Windows));
        var installed = new SoftInstalled { InstallPath = "/opt/flyenv/install", Version = new VersionId(version) };

        module.GetConfigFiles(installed).Should().ContainSingle(f =>
            f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", expected));

        module.GetConfigFiles(null).Should().BeEmpty("无版本无法确定配置文件名");
    }

    [Fact(DisplayName = "MariaDB 日志定位：error/slow 双日志")]
    public void GetLogFiles_ReturnsErrorAndSlow()
    {
        var module = new MariaDbModule(null!, new StubPlatformInfo(PlatformId.Windows));
        const string root = "/opt/flyenv/install";

        var logs = module.GetLogFiles(new SoftInstalled { InstallPath = root });
        logs.Select(f => f.Path).Should().BeEquivalentTo(new[]
        {
            Path.Combine(root, "error.log"),
            Path.Combine(root, "slow.log"),
        });
        logs.Should().OnlyContain(f => f.Kind == "log");
    }

    [Fact(DisplayName = "MariaDB 连接信息：端口/用户/库正确，连接字符串不含明文密码")]
    public void GetConnectionInfo_ExposesDefaultsWithoutPassword()
    {
        var module = new MariaDbModule(null!, new StubPlatformInfo(PlatformId.Windows));
        var info = module.GetConnectionInfo(new SoftInstalled());

        info.Port.Should().Be(3306);
        info.Username.Should().Be("root");
        info.Database.Should().Be("mysql");
        info.ConnectionString.Should().NotContainAny(new[] { "password", "pwd", "pass" }, "连接字符串不得含明文密码（安全编码 §9）");
    }
}
