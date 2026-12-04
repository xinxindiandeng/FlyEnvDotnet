using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.PostgreSQL;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// PostgreSQL 模块契约测试（P2 M1 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志·连接）。
/// </summary>
public class PostgreSqlModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "PostgreSQL Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("PostgreSQL", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // pg_ctl --version 输出：pg_ctl (PostgreSQL) 16.4
        AssertProbeRegex(profile, "pg_ctl (PostgreSQL) 16.4", "16.4");
    }

    [Fact(DisplayName = "PostgreSQL 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "postgresql-16.4.zip",
            [("pgsql/bin/pg_ctl", "pg_ctl-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new PostgreSqlModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "postgresql-16.4");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("postgresql-16.4", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "postgresql", "postgresql-16.4", "pgsql", "bin", "pg_ctl")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "PostgreSQL 配置定位：postgresql.conf")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new PostgreSqlModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "postgresql.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "postgresql.conf");
    }

    [Fact(DisplayName = "PostgreSQL 日志定位：logs/postgresql.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new PostgreSqlModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "logs", "postgresql.log"));
    }

    [Fact(DisplayName = "PostgreSQL 连接信息：端口/用户/库正确，连接字符串不含明文密码")]
    public void GetConnectionInfo_ExposesDefaultsWithoutPassword()
    {
        var module = new PostgreSqlModule(null!, new StubPlatformInfo(PlatformId.Windows));
        var info = module.GetConnectionInfo(new SoftInstalled());

        info.Port.Should().Be(5432);
        info.Username.Should().Be("postgres");
        info.Database.Should().Be("postgres");
        info.ConnectionString.Should().NotContainAny(new[] { "password", "pwd", "pass" }, "连接字符串不得含明文密码（安全编码 §9）");
    }
}
