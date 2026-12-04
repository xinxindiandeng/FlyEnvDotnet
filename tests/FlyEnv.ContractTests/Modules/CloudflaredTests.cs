using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Cloudflared;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Cloudflared 模块契约测试（demo asideIndex 20，networktunnel）。
/// </summary>
public class CloudflaredTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Cloudflared Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Cloudflared", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "cloudflared version 2024.10.0", "2024.10.0");
    }

    [Fact(DisplayName = "Cloudflared 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "cloudflared-2024.10.0.zip",
            [("cloudflared", "cloudflared-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new CloudflaredModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "cloudflared-2024.10.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("cloudflared-2024.10.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "cloudflared", "cloudflared-2024.10.0", "cloudflared")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Cloudflared 配置定位：统一约定 etc/cloudflared.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new CloudflaredModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "cloudflared.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/cloudflared.env");
    }

    [Fact(DisplayName = "Cloudflared 日志定位：统一约定 var/log/cloudflared.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new CloudflaredModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "cloudflared.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/cloudflared.log");
    }
}
