using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.DotNet;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// DotNet 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class DotNetModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "DotNet Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("DotNet", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "8.0.8", "8.0.8");
    }

    [Fact(DisplayName = "DotNet 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "dotnet-8.0.8.zip",
            [("dotnet", "dotnet-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new DotNetModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "dotnet-8.0.8");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("dotnet-8.0.8", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "dotnet", "dotnet-8.0.8", "dotnet")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "DotNet 配置定位：统一约定 dotnet.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsDotnetConf()
    {
        var module = new DotNetModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "dotnet.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/dotnet.conf");
    }

    [Fact(DisplayName = "DotNet 日志定位：统一约定 dotnet.log")]
    public void GetLogFiles_ReturnsDotnetLog()
    {
        var module = new DotNetModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "dotnet.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/dotnet.log");
    }
}
