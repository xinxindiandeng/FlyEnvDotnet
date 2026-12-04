using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Docker;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Docker 模块契约测试（P2 M3 / 验收清单 7）。
/// 断言：Profile 三平台节齐备 / 正则命中 / binLayout 受控 / 离线全链路 / 通用全链路（配置·日志定位）。
/// </summary>
public class DockerModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Docker Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Docker", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "Docker version 27.2.0", "27.2.0");
    }

    [Fact(DisplayName = "Docker 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "docker-27.2.0.zip",
            [("docker", "docker-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new DockerModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "docker-27.2.0");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("docker-27.2.0", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "docker", "docker-27.2.0", "docker")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Docker 配置定位：统一约定 daemon.json，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsDaemonJson()
    {
        var module = new DockerModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "daemon.json"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/daemon.json");
    }

    [Fact(DisplayName = "Docker 日志定位：统一约定 docker.log")]
    public void GetLogFiles_ReturnsDockerLog()
    {
        var module = new DockerModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "docker.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/docker.log");
    }
}