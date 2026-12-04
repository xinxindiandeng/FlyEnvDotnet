using System.IO;
using System.IO.Compression;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// X4 包管理页 VM 单测（P7 步骤 6）。
/// 覆盖：来源 badge 数据保留（SourceId）、已下载/已安装状态切换（对照包索引存储标注）、
/// 安装后状态刷新 + 进度条保持（InstallAsync 成功后 ProgressPercent 不归零）。
/// 经真实 PackageComposition（本地 LocalDir 源）走离线链路，P12 无 mock 框架。
/// </summary>
[Collection("package-manager-serial")]
public sealed class PackageManagerViewModelTests
{
    private static readonly ModuleFlag Nginx = new("nginx");

    // ---- 构造：真实组合 + 本地源 + 预登记条目 ----

    /// <summary>构造测试组合（LocalDir 源，离线可安装；内置源注入空实现，杜绝在线源可达性污染断言）。</summary>
    private static (PackageComposition Composition, BackgroundTaskRegistry Registry) BuildComposition(string root, string zipDir)
    {
        var registry = new BackgroundTaskRegistry();
        var events = new EventBus(LoggingBootstrapper.Configure(), registry);
        var paths = new PathConfiguration(root);
        var composition = PackageComposition.Build(paths, events, new[]
        {
            new CustomSourceConfig { SourceId = "local.test", Kind = PackageSourceKind.LocalDir, LocalDir = zipDir },
        }, builtinSource: new EmptySource());
        return (composition, registry);
    }

    /// <summary>空内置源（离线测试：内置源不参与版本枚举，仅 LocalDir 生效）。</summary>
    private sealed class EmptySource : IPackageSource
    {
        public string SourceId => "builtin.empty";
        public PackageSourceKind Kind => PackageSourceKind.OneEnvApi;
        public ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
            => ValueTask.FromResult<IReadOnlyList<OnlineVersionItem>>(Array.Empty<OnlineVersionItem>());
    }

    /// <summary>在本地源目录生成一个版本 zip（含 bin/nginx 文件）。</summary>
    private static string WriteZip(string dir, string version)
    {
        Directory.CreateDirectory(dir);
        var zipPath = Path.Combine(dir, "nginx-" + version + ".zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            archive.CreateEntry("bin/nginx").Open().Write(System.Text.Encoding.UTF8.GetBytes("nginx-bin"));
        return zipPath;
    }

    // ---- 用例 ----

    [Fact(DisplayName = "Refresh：来源 badge 数据保留 + 已下载/已安装状态标注")]
    public async Task Refresh_Should_Preserve_Source_And_Annotate_States()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        try
        {
            WriteZip(zipDir, "8.2.0");
            WriteZip(zipDir, "8.3.0");
            WriteZip(zipDir, "8.4.0"); // 未下载 → 无状态徽章
            var (composition, registry) = BuildComposition(root, zipDir);
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, zipDir);

            // 预登记：8.2.0 已下载、8.3.0 已安装（LocalDir 源版本=文件名去扩展名，形如 nginx-8.2.0）。
            await composition.Store.RegisterAsync(Entry(composition, "nginx-8.2.0", PackageState.Downloaded), CancellationToken.None);
            await composition.Store.RegisterAsync(Entry(composition, "nginx-8.3.0", PackageState.Installed), CancellationToken.None);

            await vm.RefreshCommand.ExecuteAsync(null);

            var byVersion = vm.Versions.ToDictionary(v => v.Version);
            byVersion["nginx-8.2.0"].State.Should().Be(PackageState.Downloaded);
            byVersion["nginx-8.3.0"].State.Should().Be(PackageState.Installed);
            byVersion["nginx-8.4.0"].State.Should().BeNull(); // 未下载
            byVersion.All(v => !string.IsNullOrWhiteSpace(v.Value.SourceId)).Should().BeTrue(); // 来源 badge 数据保留

            composition.Dispose();
            await registry.CancelAllAsync();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "Install：成功后状态徽章转 Installed 且进度条保持 100")]
    public async Task Install_Should_Refresh_State_And_Keep_Progress()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        try
        {
            WriteZip(zipDir, "8.2.0");
            var (composition, registry) = BuildComposition(root, zipDir);
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, zipDir);

            await vm.RefreshCommand.ExecuteAsync(null);

            // 并行全量跑时 LocalDir 枚举偶发抖动（IO/杀软瞬时异常被 Refresh catch 为空列表）：
            // 轮询重刷直到目标版本出现（消抖，对齐 LifecycleCoordinatorTests 事件轮询约定）。
            // 注意：必须 await 每次重刷——fire-and-forget 的残留刷新可能与后续 Install 交叠，
            // 完成时以空列表覆盖安装后的集合（竞态）。
            var deadline = System.Environment.TickCount64 + 5000;
            while (!vm.Versions.Any(v => v.Version == "nginx-8.2.0") && System.Environment.TickCount64 < deadline)
            {
                await Task.Delay(50);
                await vm.RefreshCommand.ExecuteAsync(null);
            }
            vm.Versions.Any(v => v.Version == "nginx-8.2.0")
                .Should().BeTrue($"并行轮询后仍无目标版本；StatusText='{vm.StatusText}'");
            vm.SelectedVersion = vm.Versions.First(v => v.Version == "nginx-8.2.0");

            await vm.InstallCommand.ExecuteAsync(null);

            vm.StatusText.Should().Contain("已安装");
            vm.Versions.First(v => v.Version == "nginx-8.2.0").State.Should().Be(PackageState.Installed); // 状态徽章切换
            vm.ProgressPercent.Should().Be(100); // 进度条保持已满，不归零

            composition.Dispose();
            await registry.CancelAllAsync();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // 构造本地包索引条目（identity 由 BuildIdentity 生成，与 VM 查询口径一致）。
    private static PackageIndexEntry Entry(PackageComposition composition, string version, PackageState state)
        => new()
        {
            Identity = PackageManager.BuildIdentity(Nginx, version, composition.Platform),
            State = state,
            Url = "local://" + version,
        };

    [Fact(DisplayName = "包管理空态文案可安全格式化（{版本} 字面花括号不触发 FormatException）")]
    public void PackageHints_Are_Formattable()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var hint = string.Format(culture, UiStrings.PkgNoVersionsHint, @"C:\x");
        var empty = string.Format(culture, UiStrings.PkgEmptyHint, "nginx", @"C:\x");
        hint.Should().Contain(@"C:\x").And.Contain("版本");
        empty.Should().Contain("nginx").And.Contain(@"C:\x").And.Contain("版本");
    }
}