using System.IO.Compression;
using FluentAssertions;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.Application.Tests;

/// <summary>
/// PackageManager 状态机集成测试（离线，A16 / 验收清单 1-8）。
/// 经本地 file:// 源（CustomSource LocalDir）走完整链路：
/// 下载（复制）→ 校验（无哈希跳过）→ 解压 → 登记；断言状态推进到 Installed。
/// 不依赖真实网络，验证 P1 编排闭环。
/// </summary>
public class PackageManagerTests
{
    [Fact(DisplayName = "InstallAsync：file:// 源离线安装，状态推进到 Installed 且解压目录落盘")]
    public async Task Install_OfflineFileSource_ReachesInstalled()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-pm-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        Directory.CreateDirectory(zipDir);
        // LocalDir 版本=文件名去扩展名（php-8.2.0.zip → "php-8.2.0"）。
        var extractShouldExist = Path.Combine(root, "modules", "php", "php-8.2.0", "bin", "php");
        try
        {
            // 准备一个本地包 zip（含 bin/php 文件，供解压校验）。
            var zipPath = Path.Combine(zipDir, "php-8.2.0.zip");
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                archive.CreateEntry("bin/php").Open().Write(System.Text.Encoding.UTF8.GetBytes("php-bin"));

            var logger = LoggingBootstrapper.Configure();
            var registry = new BackgroundTaskRegistry();
            var events = new EventBus(logger, registry);
            var paths = new PathConfiguration(root);
            var composition = PackageComposition.Build(paths, events, new[]
            {
                new CustomSourceConfig { SourceId = "local.test", Kind = PackageSourceKind.LocalDir, LocalDir = zipDir },
            });

            var flag = new ModuleFlag("php");
            var versions = await composition.Manager.FetchVersionsAsync(flag, composition.Platform, CancellationToken.None);
            // 本地源（local.test）应返回 php-8.2.0；在线 OneEnv 可能也返回版本（联网环境），只验本地版本存在。
            var target = versions.Should().Contain(v => v.Version == "php-8.2.0").Subject;

            var result = await composition.Manager.InstallAsync(target, flag, composition.Platform, null, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            File.Exists(extractShouldExist).Should().BeTrue();

            var entries = await composition.Manager.ListAsync(null, CancellationToken.None);
            entries.Should().ContainSingle().Which.State.Should().Be(PackageState.Installed);

            composition.Dispose();
            await registry.CancelAllAsync();
        }
        finally
        {
            // 守卫并发：安装/解压后台任务仍可能占用 root 子路径，吞掉良性 teardown 竞争异常。
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch (Exception ex) when (ex is DirectoryNotFoundException or IOException) { /* 残留临时目录可接受 */ }
        }
    }
}
