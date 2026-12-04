using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Ollama;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Ollama 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class OllamaModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Ollama Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Ollama", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "0.3.6", "0.3.6");
    }

    [Fact(DisplayName = "Ollama 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "ollama-0.3.6.zip",
            [("ollama", "ollama-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new OllamaModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "ollama-0.3.6");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("ollama-0.3.6", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "ollama", "ollama-0.3.6", "ollama")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Ollama 配置定位：统一约定 ollama.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsOllamaConf()
    {
        var module = new OllamaModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "ollama.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/ollama.conf");
    }

    [Fact(DisplayName = "Ollama 日志定位：统一约定 ollama.log")]
    public void GetLogFiles_ReturnsOllamaLog()
    {
        var module = new OllamaModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "ollama.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/ollama.log");
    }
}
