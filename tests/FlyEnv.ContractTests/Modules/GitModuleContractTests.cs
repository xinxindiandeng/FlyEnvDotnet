using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Git;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Git 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class GitModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Git Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Git", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "git version 2.46.0", "2.46.0");
    }

    [Fact(DisplayName = "Git 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "git-2.46.0.zip",
            [("bin/git", "git-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new GitModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "git-2.46.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("git-2.46.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "git", "git-2.46.0", "bin/git")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Git 配置定位：统一约定 gitconfig，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsGitconfig()
    {
        var module = new GitModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "gitconfig"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/gitconfig");
    }

    [Fact(DisplayName = "Git 日志定位：统一约定 git.log")]
    public void GetLogFiles_ReturnsGitLog()
    {
        var module = new GitModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "git.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/git.log");
    }
}
