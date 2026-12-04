using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Ruby;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Ruby 模块契约测试（P2 M3 / 验收清单 7）。
/// </summary>
public class RubyModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Ruby Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Ruby", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "ruby 3.3.5", "3.3.5");
    }

    [Fact(DisplayName = "Ruby 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "ruby-3.3.5.zip",
            [("bin/ruby", "ruby-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new RubyModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "ruby-3.3.5");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("ruby-3.3.5", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "ruby", "ruby-3.3.5", "bin/ruby")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Ruby 配置定位：统一约定 gemrc，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsGemrc()
    {
        var module = new RubyModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "gemrc"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/gemrc");
    }

    [Fact(DisplayName = "Ruby 日志定位：统一约定 ruby.log")]
    public void GetLogFiles_ReturnsRubyLog()
    {
        var module = new RubyModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "ruby.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/ruby.log");
    }
}
