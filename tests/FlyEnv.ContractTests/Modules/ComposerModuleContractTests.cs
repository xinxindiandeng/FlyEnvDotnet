using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Composer;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Composer 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class ComposerModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Composer Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Composer", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Composer version 2.7.9", "2.7.9");
    }

    [Fact(DisplayName = "Composer 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "composer-2.7.9.zip",
            [("composer", "composer-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ComposerModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "composer-2.7.9");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("composer-2.7.9", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "composer", "composer-2.7.9", "composer")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Composer 配置定位：统一约定 composer.json，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsComposerJson()
    {
        var module = new ComposerModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "composer.json"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/composer.json");
    }

    [Fact(DisplayName = "Composer 日志定位：统一约定 composer.log")]
    public void GetLogFiles_ReturnsComposerLog()
    {
        var module = new ComposerModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "composer.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/composer.log");
    }
}
