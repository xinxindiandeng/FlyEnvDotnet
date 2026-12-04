using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.OpenCode;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// OpenCode 模块契约测试（demo asideIndex 105，aicoding）。
/// </summary>
public class OpenCodeTests : ModuleContractTestBase
{
    [Fact(DisplayName = "OpenCode Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("OpenCode", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "opencode 1.0.0", "1.0.0");
    }

    [Fact(DisplayName = "OpenCode 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "opencode-1.0.0.zip",
            [("opencode", "opencode-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new OpenCodeModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "opencode-1.0.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("opencode-1.0.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "opencode", "opencode-1.0.0", "opencode")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "OpenCode 配置定位：统一约定 etc/opencode.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new OpenCodeModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "opencode.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/opencode.env");
    }

    [Fact(DisplayName = "OpenCode 日志定位：统一约定 var/log/opencode.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new OpenCodeModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "opencode.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/opencode.log");
    }
}
