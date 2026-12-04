using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.N8N;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// n8n 模块契约测试（demo asideIndex 100，ai）。
/// </summary>
public class N8NTests : ModuleContractTestBase
{
    [Fact(DisplayName = "n8n Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("N8N", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "n8n 1.65.0", "1.65.0");
    }

    [Fact(DisplayName = "n8n 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "n8n-1.65.0.zip",
            [("n8n", "n8n-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new N8NModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "n8n-1.65.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("n8n-1.65.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "n8n", "n8n-1.65.0", "n8n")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "n8n 配置定位：统一约定 etc/n8n.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new N8NModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "n8n.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/n8n.env");
    }

    [Fact(DisplayName = "n8n 日志定位：统一约定 var/log/n8n.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new N8NModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "n8n.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/n8n.log");
    }
}
