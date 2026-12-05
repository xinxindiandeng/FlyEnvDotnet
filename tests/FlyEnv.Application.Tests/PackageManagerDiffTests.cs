using System.IO;
using FluentAssertions;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Compression;
using FlyEnv.Infrastructure.Download;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Storage;
using FlyEnv.Core.Json;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 差分更新测试（P7 步骤 3 / 验收 5）。
/// 覆盖：ManifestDiffProvider 差异判定、DiffUpdater 仅下载差异文件（下载量 &lt; 全量）、
/// PackageManager.InstallDiffAsync 差分路径登记与不可差分回退。
/// </summary>
public class PackageManagerDiffTests
{
    // ---------- ManifestDiffProvider：差异判定 ----------

    [Fact(DisplayName = "ManifestDiffProvider：新增 + 内容变更计入差异，相同文件排除")]
    public void Diff_Should_List_Added_And_Changed_Only()
    {
        var provider = new ManifestDiffProvider();
        var installed = new PackageManifest
        {
            Version = "1.0",
            Files = new[]
            {
                new PackageManifestFile { RelativePath = "a", Sha256 = "same" },
                new PackageManifestFile { RelativePath = "b", Sha256 = "old" },
                new PackageManifestFile { RelativePath = "c", Sha256 = "same" },
            },
        };
        var target = new PackageManifest
        {
            Version = "1.1",
            Files = new[]
            {
                new PackageManifestFile { RelativePath = "a", Sha256 = "same" },  // 未变
                new PackageManifestFile { RelativePath = "b", Sha256 = "new" },   // 变更
                new PackageManifestFile { RelativePath = "c", Sha256 = "same" },  // 未变
                new PackageManifestFile { RelativePath = "d", Sha256 = "x" },     // 新增
            },
        };

        var result = provider.ComputeDiff(installed, target);

        result.IsApplicable.Should().BeTrue();
        result.HasChanges.Should().BeTrue();
        result.ChangedPaths.Should().Equal("b", "d"); // 仅变更 + 新增
    }

    [Fact(DisplayName = "ManifestDiffProvider：无清单 → 不可差分")]
    public void Diff_WithoutInstalled_Should_NotBeApplicable()
    {
        var provider = new ManifestDiffProvider();
        var target = new PackageManifest { Files = new[] { new PackageManifestFile { RelativePath = "a", Sha256 = "x" } } };

        var result = provider.ComputeDiff(null, target);

        result.IsApplicable.Should().BeFalse(); // 回退全量
    }

    [Fact(DisplayName = "ManifestDiffProvider：内容完全一致 → 无需下载")]
    public void Diff_Identical_Should_HaveNoChanges()
    {
        var provider = new ManifestDiffProvider();
        var manifest = new PackageManifest
        {
            Files = new[]
            {
                new PackageManifestFile { RelativePath = "a", Sha256 = "x" },
                new PackageManifestFile { RelativePath = "b", Sha256 = "y" },
            },
        };

        var result = provider.ComputeDiff(manifest, manifest);

        result.IsApplicable.Should().BeTrue();
        result.HasChanges.Should().BeFalse();
        result.ChangedPaths.Should().BeEmpty();
    }

    // ---------- DiffUpdater：仅下载差异文件 ----------

    [Fact(DisplayName = "DiffUpdater：仅下载差异文件，下载量显著小于全量")]
    public async Task Apply_Should_Download_Only_Changed_Files()
    {
        var root = Path.Combine(Path.GetTempPath(), "diff-" + Guid.NewGuid().ToString("N"));
        try
        {
            var oldDir = Path.Combine(root, "old");
            var newDir = Path.Combine(root, "new");
            Directory.CreateDirectory(oldDir);

            // 旧版本目录：a/c 未变文件本地存在。
            File.WriteAllBytes(Path.Combine(oldDir, "a"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(oldDir, "c"), new byte[] { 3 });

            var installed = new PackageManifest
            {
                Version = "1.0",
                Files = new[]
                {
                    new PackageManifestFile { RelativePath = "a", Sha256 = "same" },
                    new PackageManifestFile { RelativePath = "b", Sha256 = "old" },
                    new PackageManifestFile { RelativePath = "c", Sha256 = "same" },
                },
            };
            var target = new PackageManifest
            {
                Version = "1.1",
                Files = new[]
                {
                    new PackageManifestFile { RelativePath = "a", Sha256 = "same" },
                    new PackageManifestFile { RelativePath = "b", Sha256 = "new" },
                    new PackageManifestFile { RelativePath = "c", Sha256 = "same" },
                    new PackageManifestFile { RelativePath = "d", Sha256 = "x" },
                },
            };

            // 下载桩：仅应收到 b/d 两个请求。
            var stub = new StubDownloadService();
            var updater = new DiffUpdater(new ManifestDiffProvider(), stub);

            var result = await updater.ApplyAsync(installed, oldDir, target, "http://mirror/pkg", newDir, null, CancellationToken.None);

            result.IsDiff.Should().BeTrue();
            result.Succeeded.Should().BeTrue();
            // 只下载了 b + d（各 1 字节），未触碰 a/c → 下载量 2 显著小于全量 4。
            stub.RequestedUrls.Should().Equal("http://mirror/pkg/b", "http://mirror/pkg/d");
            result.DownloadedBytes.Should().Be(2);
            // 未变文件 a/c 本地复用；变更/新增 b/d 落盘。
            File.Exists(Path.Combine(newDir, "a")).Should().BeTrue();
            File.Exists(Path.Combine(newDir, "c")).Should().BeTrue();
            File.ReadAllBytes(Path.Combine(newDir, "b")).Should().Equal(new byte[] { 0 });
            File.ReadAllBytes(Path.Combine(newDir, "d")).Should().Equal(new byte[] { 0 });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "DiffUpdater：无旧清单 → 不可差分，回退全量")]
    public async Task Apply_WithoutInstalledManifest_Should_NotBeDiff()
    {
        var updater = new DiffUpdater(new ManifestDiffProvider(), new StubDownloadService());

        var result = await updater.ApplyAsync(null, "unused", new PackageManifest { Files = Array.Empty<PackageManifestFile>() }, "http://m", "new", null, CancellationToken.None);

        result.IsDiff.Should().BeFalse();
        result.Succeeded.Should().BeFalse();
    }

    // ---------- PackageManager.InstallDiffAsync：登记与回退 ----------

    [Fact(DisplayName = "InstallDiffAsync：差分成功 → 状态推进 Installed 且解压目录落盘")]
    public async Task InstallDiff_Success_Should_RegisterInstalled()
    {
        var root = Path.Combine(Path.GetTempPath(), "pmdiff-" + Guid.NewGuid().ToString("N"));
        try
        {
            var oldDir = Path.Combine(root, "modules", "php", "8.2.0");
            Directory.CreateDirectory(oldDir);
            File.WriteAllBytes(Path.Combine(oldDir, "a"), new byte[] { 1 });

            var installed = new PackageManifest { Files = new[] { new PackageManifestFile { RelativePath = "a", Sha256 = "same" } } };
            var target = new PackageManifest
            {
                Version = "8.2.1",
                Files = new[]
                {
                    new PackageManifestFile { RelativePath = "a", Sha256 = "same" },
                    new PackageManifestFile { RelativePath = "b", Sha256 = "x" },
                },
            };

            var logger = LoggingBootstrapper.Configure();
            var registry = new BackgroundTaskRegistry();
            var events = new EventBus(logger, registry);
            var paths = new PathConfiguration(root);
            var atomic = new AtomicFileStore(FlyEnvJsonContext.Default);
            var store = new PackageStore(atomic, paths.Resolve(PackageConventions.IndexFileName), FlyEnvJsonContext.Default);
            var manager = new PackageManager(
                new SourceRegistry(new StubSource(), Array.Empty<CustomSourceConfig>()),
                new StubDownloadService(),
                store,
                new SafeArchiveExtractor(),
                paths,
                events,
                new DiffUpdater(new ManifestDiffProvider(), new StubDownloadService()));

            var flag = new ModuleFlag("php");
            var platform = new DefaultPlatformInfo();
            var targetItem = new OnlineVersionItem { Url = "http://mirror/pkg", Version = "8.2.1", SourceId = "test" };

            var result = await manager.InstallDiffAsync(installed, oldDir, target, targetItem, flag, platform, null, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            var entry = await manager.ResolveAsync(PackageManager.BuildIdentity(flag, "8.2.1", platform), CancellationToken.None);
            entry.Should().NotBeNull();
            entry!.State.Should().Be(PackageState.Installed);
            Directory.Exists(Path.Combine(root, "modules", "php", "8.2.1")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---------- 测试桩 ----------

    // 下载桩：按 URL 写入长度恒定的字节（末段字符数），记录请求 URL。
    private sealed class StubDownloadService : IDownloadService
    {
        public List<string> RequestedUrls { get; } = new();
        public Task<DownloadResult> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            RequestedUrls.Add(request.Item.Url);
            var name = Path.GetFileName(request.Item.Url);
            var bytes = new byte[name.Length]; // 字节数为文件名长度，便于断言下载量
            File.WriteAllBytes(request.DestinationDir + "\\" + name, bytes);
            return Task.FromResult(new DownloadResult
            {
                Succeeded = true,
                LocalPath = request.DestinationDir + "\\" + name,
            });
        }
    }

    private sealed class StubSource : IPackageSource
    {
        public string SourceId => "stub";
        public PackageSourceKind Kind => PackageSourceKind.ManifestFile;
        public ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
            => ValueTask.FromResult<IReadOnlyList<OnlineVersionItem>>(Array.Empty<OnlineVersionItem>());
    }
}