using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Zig;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Zig 模块契约测试（demo asideIndex 19，language）。
/// </summary>
public class ZigModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Zig Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Zig", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "0.13.0", "0.13.0");
    }

    [Fact(DisplayName = "Zig 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "zig-0.13.0.zip",
            [("zig", "zig-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ZigModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "zig-0.13.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("zig-0.13.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "zig", "zig-0.13.0", "zig")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Zig 配置定位：统一约定 etc/zig.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new ZigModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "zig.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/zig.env");
    }

    [Fact(DisplayName = "Zig 日志定位：统一约定 var/log/zig.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new ZigModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "zig.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/zig.log");
    }
}
