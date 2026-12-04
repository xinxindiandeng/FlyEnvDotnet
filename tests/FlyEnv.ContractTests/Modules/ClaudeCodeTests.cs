using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.ClaudeCode;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Claude Code 模块契约测试（demo asideIndex 103，aicoding）。
/// </summary>
public class ClaudeCodeTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Claude Code Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("ClaudeCode", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "1.0.52 (Claude Code)", "1.0.52");
    }

    [Fact(DisplayName = "Claude Code 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "claudecode-1.0.52.zip",
            [("claude", "claude-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ClaudeCodeModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "claudecode-1.0.52");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("claudecode-1.0.52", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "claudecode", "claudecode-1.0.52", "claude")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Claude Code 配置定位：统一约定 etc/claudecode.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new ClaudeCodeModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "claudecode.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/claudecode.env");
    }

    [Fact(DisplayName = "Claude Code 日志定位：统一约定 var/log/claudecode.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new ClaudeCodeModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "claudecode.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/claudecode.log");
    }
}
