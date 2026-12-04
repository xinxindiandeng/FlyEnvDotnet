using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Erlang;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Erlang 模块契约测试（demo asideIndex 19，language）。
/// </summary>
public class ErlangModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Erlang Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Erlang", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Erlang/OTP 26 [erts-14.2.5]", "26");
    }

    [Fact(DisplayName = "Erlang 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "erlang-26.2.5.zip",
            [("erl", "erl-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new ErlangModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "erlang-26.2.5");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("erlang-26.2.5", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "erlang", "erlang-26.2.5", "erl")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Erlang 配置定位：统一约定 etc/erlang.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsConfig()
    {
        var module = new ErlangModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "erlang.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/erlang.env");
    }

    [Fact(DisplayName = "Erlang 日志定位：统一约定 var/log/erlang.log")]
    public void GetLogFiles_ReturnsLog()
    {
        var module = new ErlangModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "erlang.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/erlang.log");
    }
}
