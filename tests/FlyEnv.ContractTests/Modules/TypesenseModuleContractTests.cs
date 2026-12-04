using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Typesense;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Typesense 模块契约测试（demo asideIndex 3，searchEngine）。
/// </summary>
public class TypesenseModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Typesense Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Typesense", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "typesense-server, v27.1", "27.1");
    }

    [Fact(DisplayName = "Typesense 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "typesense-27.1.zip",
            [("typesense-server", "typesense-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new TypesenseModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "typesense-27.1");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("typesense-27.1", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "typesense", "typesense-27.1", "typesense-server")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Typesense 配置定位：统一约定 etc/typesense.ini，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsTypesenseIni()
    {
        var module = new TypesenseModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "typesense.ini"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/typesense.ini");
    }

    [Fact(DisplayName = "Typesense 日志定位：统一约定 var/log/typesense.log")]
    public void GetLogFiles_ReturnsTypesenseLog()
    {
        var module = new TypesenseModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "typesense.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/typesense.log");
    }
}
