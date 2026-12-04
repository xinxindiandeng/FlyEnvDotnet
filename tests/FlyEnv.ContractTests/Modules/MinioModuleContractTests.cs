using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Minio;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Minio 模块契约测试（P2 M2 / 验收清单 7）。
/// </summary>
public class MinioModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Minio Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Minio", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        AssertProbeRegex(profile, "version 1.2.3", "1.2.3");
    }

    [Fact(DisplayName = "Minio 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "minio-1.2.3.zip",
            [("minio", "minio-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new MinioModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "minio-1.2.3");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("minio-1.2.3", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            File.Exists(Path.Combine(fixture.Root, "modules", "minio", "minio-1.2.3", "minio")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Fact(DisplayName = "Minio 配置定位：统一约定 minio.conf，无版本=模板相对路径")]
    public void GetConfigFiles_ReturnsMinioConf()
    {
        var module = new MinioModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetConfigFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", "etc", "minio.conf"));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == "etc/minio.conf");
    }

    [Fact(DisplayName = "Minio 日志定位：统一约定 minio.log")]
    public void GetLogFiles_ReturnsMinioLog()
    {
        var module = new MinioModule(null!, new StubPlatformInfo(PlatformId.Windows));

        module.GetLogFiles(new SoftInstalled { InstallPath = "/opt/flyenv/install" })
            .Should().ContainSingle(f => f.Kind == "log" && f.Path == Path.Combine("/opt/flyenv/install", "var", "log", "minio.log"));

        module.GetLogFiles(null).Should().ContainSingle(f => f.Path == "var/log/minio.log");
    }
}
