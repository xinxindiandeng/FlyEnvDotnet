using System.IO.Compression;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.ContractTests.TestFixtures;

/// <summary>
/// 离线包夹具：为契约测试生成临时 LocalDir 源（微型 zip 伪 bin），
/// 经 PackageComposition 装配 PackageManager 全链路（不联网）。
/// 用法：CreateAsync → 执行测试 → Dispose/清理。
/// </summary>
public static class OfflinePackageFixture
{
    /// <summary>
    /// 创建离线装配：临时根目录 + 微型 zip + LocalDir 自定义源。
    /// </summary>
    /// <param name="zipFileName">zip 文件名（版本 = 去扩展名）。</param>
    /// <param name="entries">zip 条目（相对路径 → 内容）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>（装配结果，版本号，临时根目录）。</returns>
    public static async Task<(PackageComposition Composition, string Version, string Root)> CreateAsync(
        string zipFileName,
        IReadOnlyList<(string Path, string Content)> entries,
        CancellationToken ct)
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-ct-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        Directory.CreateDirectory(zipDir);

        var zipPath = Path.Combine(zipDir, zipFileName);
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open());
                await writer.WriteAsync(content);
            }
        }

        var logger = LoggingBootstrapper.Configure();
        var registry = new BackgroundTaskRegistry();
        var events = new EventBus(logger, registry);
        var paths = new PathConfiguration(root);
        var composition = PackageComposition.Build(paths, events, new[]
        {
            new CustomSourceConfig { SourceId = "local.test", Kind = PackageSourceKind.LocalDir, LocalDir = zipDir },
        });

        return (composition, Path.GetFileNameWithoutExtension(zipFileName), root);
    }

    /// <summary>
    /// 安全清理临时根目录：存在才删除；全量并行跑测试时，安装/解压后台任务仍可能写 root 子路径，
    /// 导致无守卫的 recursive 删除抛 DirectoryNotFoundException/IOException——这里统一吞掉并发竞争异常。
    /// </summary>
    public static void Cleanup(string root)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        try { Directory.Delete(root, recursive: true); }
        catch (Exception ex) when (ex is DirectoryNotFoundException or IOException)
        {
            // 并发清理竞争（后台任务仍占用子路径）：测试失败仅表现为残留临时目录，非逻辑错误。
        }
    }
}
