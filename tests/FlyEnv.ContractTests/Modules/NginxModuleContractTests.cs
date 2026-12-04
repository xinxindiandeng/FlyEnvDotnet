using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Modules.Nginx;

namespace FlyEnv.ContractTests.Modules;

/// <summary>
/// Nginx 模块契约测试（P2 M1.1 / 验收清单 7）。
/// 断言：Profile 解析合法且三平台节齐备 / probe 正则命中 stderr 样本 / binLayout 位于安装根 /
/// 离线全链路（fetch→download(file://)→SHA256→解压→bin 定位）/ 通用全链路（配置与日志定位）。
/// </summary>
public class NginxModuleContractTests : ModuleContractTestBase
{
    [Fact(DisplayName = "Nginx Profile：三平台节齐备、正则命中、binLayout 受控")]
    public async Task Profile_Validates()
    {
        var profile = await LoadProfileAsync("Nginx", CancellationToken.None);

        AssertPlatformComplete(profile);
        AssertBinLayoutWithinRoot(profile);
        // nginx -v 输出在 stderr：nginx version: nginx/1.26.2
        AssertProbeRegex(profile, "nginx version: nginx/1.26.2", "1.26.2");
    }

    [Fact(DisplayName = "Nginx 安装：离线 LocalDir 源端到端（含 bin 定位）")]
    public async Task Install_OfflineEndToEnd()
    {
        var fixture = await TestFixtures.OfflinePackageFixture.CreateAsync(
            "nginx-1.26.2.zip",
            [("bin/nginx", "nginx-bin")],
            CancellationToken.None);
        try
        {
            var adapter = new PackageInstallerAdapter(fixture.Composition.Manager);
            var module = new NginxModule(adapter, fixture.Composition.Platform);

            var versions = new List<OnlineVersionItem>();
            await foreach (var v in module.FetchOnlineVersionsAsync(CancellationToken.None))
                versions.Add(v);
            versions.Should().Contain(v => v.Version == "nginx-1.26.2");

            var events = new List<OperationEvent>();
            await foreach (var e in module.InstallAsync("nginx-1.26.2", CancellationToken.None))
                events.Add(e);
            events.Should().Contain(e => e.Kind == OperationEventKind.Completed);

            // bin 定位：解压目录按 modules/<app>/<version>/binLayout 落盘。
            File.Exists(Path.Combine(fixture.Root, "modules", "nginx", "nginx-1.26.2", "bin", "nginx")).Should().BeTrue();
        }
        finally
        {
            fixture.Composition.Dispose();
            TestFixtures.OfflinePackageFixture.Cleanup(fixture.Root);
        }
    }

    [Theory(DisplayName = "Nginx 配置定位：Windows=conf，Unix=common/conf，无版本=模板相对路径")]
    [InlineData(PlatformId.Windows, "conf/nginx.conf", "conf/nginx.conf")]
    [InlineData(PlatformId.Linux, "common/conf/nginx.conf", "common/conf/nginx.conf")]
    [InlineData(PlatformId.MacOS, "common/conf/nginx.conf", "common/conf/nginx.conf")]
    public void GetConfigFiles_LocalizesByPlatform(PlatformId os, string withVersion, string template)
    {
        var module = new NginxModule(null!, new StubPlatformInfo(os));

        var installed = new SoftInstalled { InstallPath = "/opt/flyenv/install" };
        module.GetConfigFiles(installed).Should().ContainSingle(f =>
            f.Kind == "config" && f.Path == Path.Combine("/opt/flyenv/install", withVersion.Replace('/', Path.DirectorySeparatorChar)));

        module.GetConfigFiles(null).Should().ContainSingle(f => f.Path == template);
    }

    [Theory(DisplayName = "Nginx 日志定位：error/access 双日志，Windows=logs，Unix=common/logs")]
    [InlineData(PlatformId.Windows, "logs")]
    [InlineData(PlatformId.Linux, "common/logs")]
    [InlineData(PlatformId.MacOS, "common/logs")]
    public void GetLogFiles_LocalizesByPlatform(PlatformId os, string logDir)
    {
        var module = new NginxModule(null!, new StubPlatformInfo(os));
        const string root = "/opt/flyenv/install";

        var logs = module.GetLogFiles(new SoftInstalled { InstallPath = root });
        logs.Select(f => f.Path)
            .Should().BeEquivalentTo(new[]
            {
                Path.Combine(root, $"{logDir}/error.log".Replace('/', Path.DirectorySeparatorChar)),
                Path.Combine(root, $"{logDir}/access.log".Replace('/', Path.DirectorySeparatorChar)),
            });
        logs.Should().OnlyContain(f => f.Kind == "log");
    }
}
