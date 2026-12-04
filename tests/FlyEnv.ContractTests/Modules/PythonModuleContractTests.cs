using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Python;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Python 模块契约测试（P2 M1 / 验收清单 7）。
/// </summary>
public class PythonModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Python Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Python", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // python --version 输出：Python 3.12.5
        AssertProbeRegex(profile, "Python 3.12.5", "3.12.5");
    }

    [Fact(DisplayName = "Python 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "python-3.12.5.zip",
            [("python.exe", "python-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new PythonModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "python-3.12.5");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("python-3.12.5", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "python", "python-3.12.5", "python.exe")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Python 配置定位：统一约定 pip.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsPipConf()
    {
        var module = new PythonModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "pip.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/pip.conf");
    }

    [Fact(DisplayName = "Python 日志定位：统一约定 pip.log")]
    public void GetLogFiles_ReturnsPipLog()
    {
        var module = new PythonModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "pip.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/pip.log");
    }
}
