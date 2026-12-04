using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.GoLang;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// GoLang 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class GoLangModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "GoLang Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("GoLang", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "go version go1.23.0", "1.23.0");
    }

    [Fact(DisplayName = "GoLang 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "golang-1.23.0.zip",
            [("bin/go", "go-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new GoLangModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "golang-1.23.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("golang-1.23.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "golang", "golang-1.23.0", "bin/go")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "GoLang 配置定位：统一约定 go.env，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsGoEnv()
    {
        var module = new GoLangModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "go.env"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/go.env");
    }

    [Fact(DisplayName = "GoLang 日志定位：统一约定 go.log")]
    public void GetLogFiles_ReturnsGoLog()
    {
        var module = new GoLangModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "go.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/go.log");
    }
}
