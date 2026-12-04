using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Mkcert;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// MkCert 模块契约测试（demo asideIndex 23，console）。
/// </summary>
public class MkcertTests : ModuleContractTestBase
{
    [Fact(DisplayName = "MkCert Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Mkcert", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "v1.4.4", "1.4.4");
    }

    [Fact(DisplayName = "MkCert 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "mkcert-1.4.4.zip",
            [("mkcert", "mkcert-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new MkcertModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "mkcert-1.4.4");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("mkcert-1.4.4", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "mkcert", "mkcert-1.4.4", "mkcert")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "MkCert 配置定位：统一约定 etc/mkcert.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new MkcertModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "mkcert.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/mkcert.env");
    }

    [Fact(DisplayName = "MkCert 日志定位：统一约定 var/log/mkcert.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new MkcertModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "mkcert.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/mkcert.log");
    }
}
