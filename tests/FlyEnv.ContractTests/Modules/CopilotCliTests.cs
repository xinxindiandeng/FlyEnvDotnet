using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.CopilotCli;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// GitHub Copilot CLI 模块契约测试（demo asideIndex 107，aicoding）。
/// </summary>
public class CopilotCliTests : ModuleContractTestBase
{
    [Fact(DisplayName = "GitHub Copilot CLI Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("CopilotCli", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "GitHub Copilot CLI version 0.0.355", "0.0.355");
    }

    [Fact(DisplayName = "GitHub Copilot CLI 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "copilotcli-0.0.355.zip",
            [("copilot", "copilot-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new CopilotCliModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "copilotcli-0.0.355");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("copilotcli-0.0.355", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "copilotcli", "copilotcli-0.0.355", "copilot")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "GitHub Copilot CLI 配置定位：统一约定 etc/copilotcli.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new CopilotCliModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "copilotcli.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/copilotcli.env");
    }

    [Fact(DisplayName = "GitHub Copilot CLI 日志定位：统一约定 var/log/copilotcli.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new CopilotCliModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "copilotcli.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/copilotcli.log");
    }
}
