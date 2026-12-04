using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Node;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Node.js 模块契约测试（P2 M1 / 验收清单 7）。
/// </summary>
public class NodeModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Node Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Node", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // node -v 输出：v20.17.0
        AssertProbeRegex(profile, "v20.17.0", "20.17.0");
    }

    [Fact(DisplayName = "Node 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "node-20.17.0.zip",
            [("bin/node", "node-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new NodeModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "node-20.17.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("node-20.17.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "node", "node-20.17.0", "bin", "node")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Node 配置定位：统一约定 npmrc，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsNpmrc()
    {
        var module = new NodeModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "npmrc"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/npmrc");
    }

    [Fact(DisplayName = "Node 日志定位：统一约定 npm.log")]
    public void GetLogFiles_ReturnsNpmLog()
    {
        var module = new NodeModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "npm.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/npm.log");
    }
}
