using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Perl;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Perl 模块契约测试（demo asideIndex 19，language）。
/// </summary>
public class PerlModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Perl Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Perl", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "v5.38.0", "5.38.0");
    }

    [Fact(DisplayName = "Perl 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "perl-5.38.0.zip",
            [("perl", "perl-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new PerlModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "perl-5.38.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("perl-5.38.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "perl", "perl-5.38.0", "perl")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Perl 配置定位：统一约定 etc/perl.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new PerlModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "perl.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/perl.env");
    }

    [Fact(DisplayName = "Perl 日志定位：统一约定 var/log/perl.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new PerlModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "perl.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/perl.log");
    }
}
