using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.SwooleCli;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// SwooleCli 模块契约测试（demo asideIndex 8，language）。
/// </summary>
public class SwooleCliModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "SwooleCli Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("SwooleCli", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "swoole-cli version 5.1.2", "5.1.2");
    }

    [Fact(DisplayName = "SwooleCli 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "swoole-cli-5.1.2.zip",
            [("swoole-cli", "swoole-cli-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new SwooleCliModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "swoole-cli-5.1.2");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("swoole-cli-5.1.2", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "swoole-cli", "swoole-cli-5.1.2", "swoole-cli")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "SwooleCli 配置定位：统一约定 etc/swoole.ini，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsSwooleIni()
    {
        var module = new SwooleCliModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "swoole.ini"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/swoole.ini");
    }

    [Fact(DisplayName = "SwooleCli 日志定位：统一约定 var/log/swoole-cli.log")]
    public void GetLogFiles_ReturnsSwooleLog()
    {
        var module = new SwooleCliModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "swoole-cli.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/swoole-cli.log");
    }
}
