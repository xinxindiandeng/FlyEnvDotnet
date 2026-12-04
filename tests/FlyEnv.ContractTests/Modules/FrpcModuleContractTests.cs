using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Frpc;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// frpc 模块契约测试（P2 M3 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class FrpcModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "frpc Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Frpc", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "0.61.0", "0.61.0");
    }

    [Fact(DisplayName = "frpc 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "frpc-0.61.0.zip",
            [("frpc", "frpc-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new FrpcModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "frpc-0.61.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("frpc-0.61.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "frpc", "frpc-0.61.0", "frpc")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "frpc 配置定位：统一约定 frpc.toml，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsFrpcToml()
    {
        var module = new FrpcModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "frpc.toml"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/frpc.toml");
    }

    [Fact(DisplayName = "frpc 日志定位：统一约定 frpc.log")]
    public void GetLogFiles_ReturnsFrpcLog()
    {
        var module = new FrpcModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "frpc.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/frpc.log");
    }
}