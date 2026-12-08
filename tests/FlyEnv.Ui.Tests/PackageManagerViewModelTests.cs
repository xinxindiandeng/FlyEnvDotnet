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
using FlyEnv.Ui.Controls;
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
    private static (PackageComposition Composition, BackgroundTaskRegistry Registry) BuildComposition(
        string root, string zipDir, IPackageSource? builtin = null)
    {
        var registry = new BackgroundTaskRegistry();
        var events = new EventBus(LoggingBootstrapper.Configure(), registry);
        var paths = new PathConfiguration(root);
        var composition = PackageComposition.Build(paths, events, new[]
        {
            new CustomSourceConfig { SourceId = "local.test", Kind = PackageSourceKind.LocalDir, LocalDir = zipDir },
        }, builtinSource: builtin ?? new EmptySource());
        return (composition, registry);
    }

    /// <summary>会记数的内置源：用来证明某条路径**没有**发起在线查询。</summary>
    private sealed class CountingSource : IPackageSource
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);
        public string SourceId => "builtin.counting";
        public PackageSourceKind Kind => PackageSourceKind.OneEnvApi;

        public ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return ValueTask.FromResult<IReadOnlyList<OnlineVersionItem>>(Array.Empty<OnlineVersionItem>());
        }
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

    // ---- 空态与未选版本：这两条是「用户第一次打开商店」的必经路径 ----

    [Fact(DisplayName = "Refresh：源里没有任何版本 → 引导文案给出本地包目录（不能只显示空白列表）")]
    public async Task Refresh_NoVersions_HintsLocalDir()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var emptyZipDir = Path.Combine(root, "no-zips");
        Directory.CreateDirectory(emptyZipDir);
        var (composition, registry) = BuildComposition(root, emptyZipDir);
        try
        {
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, emptyZipDir);

            await vm.RefreshCommand.ExecuteAsync(null);

            vm.Versions.Should().BeEmpty();
            vm.StatusText.Should().Contain(emptyZipDir, "空态必须告诉用户把包放哪");
            vm.IsBusy.Should().BeFalse();
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "Install：未选版本 → 提示先选版本，不发起安装")]
    public async Task Install_WithoutSelection_Hints()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        WriteZip(zipDir, "8.2.0");
        var (composition, registry) = BuildComposition(root, zipDir);
        try
        {
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, zipDir);
            await vm.RefreshCommand.ExecuteAsync(null);
            vm.SelectedVersion = null;

            await vm.InstallCommand.ExecuteAsync(null);

            vm.StatusText.Should().Be(UiStrings.StatusSelectFirst);
            vm.IsBusy.Should().BeFalse("提前返回也必须保持按钮可用");
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- 不受信源确认：安全边界，用户点「取消」必须真的不装 ----

    [Fact(DisplayName = "Install：不受信源 + 用户取消确认 → 不安装（安全边界不能被绕过）")]
    public async Task Install_UntrustedSource_Declined_DoesNotInstall()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        var zipPath = WriteZip(zipDir, "8.2.0");
        var (composition, registry) = BuildComposition(root, zipDir);
        try
        {
            var asked = 0;
            var vm = new PackageManagerViewModel(
                composition.Manager, composition.Platform, Nginx, zipDir,
                confirmUntrusted: _ =>
                {
                    asked++;
                    return Task.FromResult(false); // 用户点取消
                });
            vm.SelectedVersion = new OnlineVersionItem
            {
                Version = "nginx-8.2.0",
                Url = new Uri(zipPath).AbsoluteUri,
                SourceId = "local.test",
            };

            await vm.InstallCommand.ExecuteAsync(null);

            asked.Should().Be(1, "不受信源必须先问一次");
            vm.StatusText.Should().Be(UiStrings.StatusCancelled);
            var entries = await composition.Store.ListAsync(Nginx, CancellationToken.None);
            entries.Should().BeEmpty("用户取消后不能留下任何安装登记");
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "Install：内置受信源不弹确认（不能每次装官方包都打断用户）")]
    public async Task Install_TrustedSource_NoConfirm()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        var zipPath = WriteZip(zipDir, "8.2.0");
        var (composition, registry) = BuildComposition(root, zipDir);
        try
        {
            var asked = 0;
            var vm = new PackageManagerViewModel(
                composition.Manager, composition.Platform, Nginx, zipDir,
                confirmUntrusted: _ =>
                {
                    asked++;
                    return Task.FromResult(true);
                });
            vm.SelectedVersion = new OnlineVersionItem
            {
                Version = "nginx-8.2.0",
                Url = new Uri(zipPath).AbsoluteUri,
                SourceId = PackageConventions.SourceIdPrefixBuiltin + "oneenv",
            };

            await vm.InstallCommand.ExecuteAsync(null);

            asked.Should().Be(0, "内置源是受信的，不该弹确认");
            // 这里只锁「不弹确认」：这条用例的 SourceId 是内置前缀，实际下载地址是本地文件，
            // 安装本身成不成功取决于源解析口径，不属于本用例要证明的事（成功路径由上面 Install 用例覆盖）。
            vm.StatusText.Should().NotBe(UiStrings.StatusCancelled);
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- 下载进度：进度条与文案的三种状态 ----

    [Fact(DisplayName = "进度：中间进度只更新百分比，不覆盖状态文案")]
    public void Progress_Midway_UpdatesPercentOnly()
    {
        using var bare = NewBareVm();
        var vm = bare.Vm;
        vm.StatusText = "下载中";

        ((IProgress<DownloadProgress>)vm).Report(new DownloadProgress { ReceivedBytes = 42, TotalBytes = 100 });

        vm.ProgressPercent.Should().Be(42);
        vm.StatusText.Should().Be("下载中");
    }

    [Fact(DisplayName = "进度：Completed → 提示解压中（下载完到装好之间不能显示成「已装」）")]
    public void Progress_Completed_ShowsExtracting()
    {
        using var bare = NewBareVm();
        var vm = bare.Vm;

        ((IProgress<DownloadProgress>)vm).Report(new DownloadProgress { ReceivedBytes = 1, TotalBytes = 1, Completed = true });

        vm.ProgressPercent.Should().Be(100);
        vm.StatusText.Should().Be(UiStrings.StatusExtracting);
    }

    [Fact(DisplayName = "进度：带 Error → 状态栏给通用语 + 码，诊断正文进悬停详情")]
    public void Progress_WithError_ShowsError()
    {
        using var bare = NewBareVm();
        var vm = bare.Vm;

        ((IProgress<DownloadProgress>)vm).Report(new DownloadProgress { ReceivedBytes = 37, TotalBytes = 100, Error = "连接被重置" });

        vm.StatusText.Should().Contain(FailureText.NoCode, "状态栏只放可检索的码");
        vm.StatusText.Should().NotContain("连接被重置", "诊断正文不进状态栏——非中文用户看不懂中文报错");
        vm.StatusDetail.Should().Be("连接被重置", "正文不能丢：它要挂在悬停提示上");
        vm.StatusDetailTip.Should().Be("连接被重置");
    }

    // 只需要一个不落盘的 VM（进度/导入失败路径不走 manager）。
    // 必须返回可释放对象：早期版本直接返回 VM，root 目录与 composition 都没人收，
    // 一次全量测试就在 %TEMP% 里留下十几个 `vmpkg-*` 目录（FLY1606）。
    private static BareVm NewBareVm()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var (composition, _) = BuildComposition(root, Path.Combine(root, "zips"));
        var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, Path.Combine(root, "zips"));
        return new BareVm(vm, composition, root);
    }

    /// <summary>裸 VM 夹具：Dispose 时释放 composition 并删掉它用的临时目录。</summary>
    private sealed class BareVm : IDisposable
    {
        public BareVm(PackageManagerViewModel vm, IDisposable composition, string root)
        {
            Vm = vm;
            _composition = composition;
            _root = root;
        }

        private readonly IDisposable _composition;
        private readonly string _root;

        public PackageManagerViewModel Vm { get; }

        public void Dispose()
        {
            _composition.Dispose();
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }

    // ---- 导入本地包：路径不存在要提示，重名不能覆盖已有包 ----

    [Fact(DisplayName = "导入：路径为空/不存在 → 提示，不创建 downloads 目录")]
    public async Task Import_MissingPath_Hints()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var downloads = Path.Combine(root, "downloads");
        var (composition, registry) = BuildComposition(root, Path.Combine(root, "zips"));
        try
        {
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, downloads);

            await vm.ImportLocalPackageCommand.ExecuteAsync(Path.Combine(root, "nope.zip"));

            vm.StatusText.Should().Be(UiStrings.StatusImportMissing);
            Directory.Exists(downloads).Should().BeFalse("导入失败不该顺手建目录");
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "导入：同名包再导一次 → 加序号另存，不覆盖已有包")]
    public async Task Import_DuplicateName_KeepsBoth()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var downloads = Path.Combine(root, "downloads");
        var sourceDir = Path.Combine(root, "incoming");
        Directory.CreateDirectory(sourceDir);
        var src = Path.Combine(sourceDir, "nginx-8.2.0.zip");
        using (var archive = ZipFile.Open(src, ZipArchiveMode.Create))
            archive.CreateEntry("bin/nginx").Open().Write(System.Text.Encoding.UTF8.GetBytes("x"));
        var (composition, registry) = BuildComposition(root, Path.Combine(root, "zips"));
        try
        {
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, downloads);

            await vm.ImportLocalPackageCommand.ExecuteAsync(src);
            await vm.ImportLocalPackageCommand.ExecuteAsync(src);

            var files = Directory.GetFiles(downloads).Select(Path.GetFileName).ToArray();
            files.Should().HaveCount(2, "同名包要保留两份（一份是用户新导入的）");
            files.Should().Contain("nginx-8.2.0.zip");
            files.Should().Contain(f => f != "nginx-8.2.0.zip", "第二份必须改名而不是覆盖");
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- 本地优先：进页面先给本地版本，不发网络请求 ----

    [Fact(DisplayName = "本地优先：构造后即列出已下载/已安装版本，且不发起在线查询")]
    public async Task LoadCompleted_ListsLocalVersions_WithoutNetwork()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        var zipPath = WriteZip(zipDir, "8.2.0");
        var counting = new CountingSource();
        var (composition, registry) = BuildComposition(root, zipDir, counting);
        try
        {
            await composition.Store.RegisterAsync(new PackageIndexEntry
            {
                Identity = PackageManager.BuildIdentity(Nginx, "8.2.0", composition.Platform),
                State = PackageState.Downloaded,
                ZipPath = zipPath,
                Url = "https://example.invalid/nginx-8.2.0.zip",
            }, CancellationToken.None);

            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, zipDir);
            await vm.LoadCompleted;

            vm.Versions.Select(v => v.Version).Should().Equal("8.2.0");
            vm.Versions[0].State.Should().Be(PackageState.Downloaded, "本地条目要带状态徽章");
            counting.Calls.Should().Be(0, "本地载入不能偷偷查在线源（离线时那会是一段白等）");
            vm.IsBusy.Should().BeFalse();
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "本地优先：已下载的包直接装本地 zip，不去网络重下")]
    public async Task Install_UsesLocalZip_WhenAlreadyDownloaded()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        var zipPath = WriteZip(zipDir, "8.2.0");
        var (composition, registry) = BuildComposition(root, zipDir);
        try
        {
            // Url 指向必然连不上的地址：装成功就只能是因为用了本地 zip。
            await composition.Store.RegisterAsync(new PackageIndexEntry
            {
                Identity = PackageManager.BuildIdentity(Nginx, "8.2.0", composition.Platform),
                State = PackageState.Downloaded,
                ZipPath = zipPath,
                Url = "https://127.0.0.1:1/nginx-8.2.0.zip",
            }, CancellationToken.None);

            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, zipDir);
            await vm.LoadCompleted;
            vm.SelectedVersion = vm.Versions.Single();

            await vm.InstallCommand.ExecuteAsync(null);

            vm.StatusText.Should().Contain("已安装", $"实际='{vm.StatusText}'");
            vm.ProgressPercent.Should().Be(100);
            vm.IsDownloading.Should().BeFalse("装完要把下载态收掉");
            vm.Versions.Single().State.Should().Be(PackageState.Installed);
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "刷新：在线源没列出的本地已装版本不会被抹掉")]
    public async Task Refresh_KeepsLocalOnlyVersions()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        var cacheDir = Path.Combine(root, "cache"); // 不在任何源里：只作为索引条目的 zip 落点
        var zipPath = WriteZip(cacheDir, "8.3.0");
        var (composition, registry) = BuildComposition(root, zipDir, new FixedSource("8.4.0"));
        try
        {
            await composition.Store.RegisterAsync(new PackageIndexEntry
            {
                Identity = PackageManager.BuildIdentity(Nginx, "8.3.0", composition.Platform),
                State = PackageState.Installed,
                ZipPath = zipPath,
                Url = "https://example.invalid/nginx-8.3.0.zip",
            }, CancellationToken.None);

            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, zipDir);
            await vm.LoadCompleted;
            await vm.RefreshCommand.ExecuteAsync(null);

            vm.Versions.Select(v => v.Version).Should().Contain("8.4.0").And.Contain("8.3.0",
                "在线源下架了用户装着的版本，不能因此把它从列表里抹掉");
            vm.Versions.First(v => v.Version == "8.3.0").State.Should().Be(PackageState.Installed);
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- 卸载：原版是"能装也能删"，删不干净等于没删 ----

    [Fact(DisplayName = "卸载：真删磁盘目录 + 徽章消失 + 按钮切回「安装」")]
    public async Task Uninstall_DeletesDirectoryAndClearsBadge()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        WriteZip(zipDir, "8.2.0");
        var (composition, registry) = BuildComposition(root, zipDir);
        try
        {
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, zipDir);
            await vm.RefreshCommand.ExecuteAsync(null);
            vm.SelectedVersion = vm.Versions.First(v => v.Version == "nginx-8.2.0");
            vm.CanInstall.Should().BeTrue("未安装的版本只能装");
            vm.CanUninstall.Should().BeFalse("未安装的版本没有可卸的东西");

            await vm.InstallCommand.ExecuteAsync(null);
            vm.CanUninstall.Should().BeTrue("装好之后按钮要切成「卸载」");
            vm.CanInstall.Should().BeFalse();

            var entry = (await composition.Store.ListAsync(Nginx, CancellationToken.None)).Single();
            Directory.Exists(entry.ExtractDir).Should().BeTrue();

            await vm.UninstallCommand.ExecuteAsync(null);

            vm.StatusText.Should().Be(UiStrings.StatusUninstalled);
            Directory.Exists(entry.ExtractDir).Should().BeFalse("卸载必须删磁盘目录——只删索引是上一版的假卸载");
            vm.Versions.Should().ContainSingle().Which.State.Should().BeNull("卸载后 Installed 徽章要消失");
            (await composition.Store.ListAsync(Nginx, CancellationToken.None)).Should().BeEmpty();
            vm.CanInstall.Should().BeTrue("卸完又能装了");
            vm.CanUninstall.Should().BeFalse();
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "卸载：未选版本 → 提示先选，不误删任何东西")]
    public async Task Uninstall_WithoutSelection_Hints()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        WriteZip(zipDir, "8.2.0");
        var (composition, registry) = BuildComposition(root, zipDir);
        try
        {
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, zipDir);
            await vm.RefreshCommand.ExecuteAsync(null);
            vm.SelectedVersion = null;

            await vm.UninstallCommand.ExecuteAsync(null);

            vm.StatusText.Should().Be(UiStrings.StatusSelectFirst);
            vm.IsBusy.Should().BeFalse("提前返回不能把按钮锁死");
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- 空态文案：把"正在查"显示成"没有"会让人以为源里真的没东西 ----

    [Fact(DisplayName = "空态：忙碌时说「查询中」，空闲时才说「暂无版本」")]
    public void EmptyText_DistinguishesFetchingFromEmpty()
    {
        using var bare = NewBareVm();
        var vm = bare.Vm;

        vm.EmptyText.Should().Be(UiStrings.PkgNoVersions);

        vm.IsBusy = true;
        vm.EmptyText.Should().NotBe(UiStrings.PkgNoVersions);
        vm.EmptyText.Should().Contain("nginx", "要说清正在查哪个模块的版本");
    }

    // ---- 进页面自动拉在线版本：只拉一次，失败保持静默 ----

    [Fact(DisplayName = "自动加载：同一页面实例只查一次在线源（切页签回来不重复请求）")]
    public async Task LoadOnline_FetchesOnlyOnce()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        var counting = new CountingSource();
        var (composition, registry) = BuildComposition(root, Path.Combine(root, "zips"), counting);
        try
        {
            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, Path.Combine(root, "zips"));

            await vm.LoadOnlineCommand.ExecuteAsync(null);
            await vm.LoadOnlineCommand.ExecuteAsync(null);

            counting.Calls.Should().Be(1, "自动加载是「进页面顺手拉一次」，不是每次挂载都发请求");
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "自动加载：在线源不可达 → 保持静默，不把本地列表糊成失败")]
    public async Task LoadOnline_FailureStaysSilent()
    {
        var root = Path.Combine(Path.GetTempPath(), "vmpkg-" + Guid.NewGuid().ToString("N"));
        // zip 放在源目录之外：本地源目录保持为空，这样"唯一可查的源"就是那个必失败的源
        // （否则 LocalDir 源会正常返回版本，这条用例就测不到失败路径）。
        var cacheDir = Path.Combine(root, "cache");
        var zipPath = WriteZip(cacheDir, "8.2.0");
        var emptyZipDir = Path.Combine(root, "no-zips");
        Directory.CreateDirectory(emptyZipDir);
        var (composition, registry) = BuildComposition(root, emptyZipDir, new ThrowingSource());
        try
        {
            await composition.Store.RegisterAsync(new PackageIndexEntry
            {
                Identity = PackageManager.BuildIdentity(Nginx, "8.2.0", composition.Platform),
                State = PackageState.Downloaded,
                ZipPath = zipPath,
                Url = "https://example.invalid/nginx-8.2.0.zip",
            }, CancellationToken.None);

            var vm = new PackageManagerViewModel(composition.Manager, composition.Platform, Nginx, emptyZipDir);
            await vm.LoadCompleted;
            var before = vm.StatusText;

            await vm.LoadOnlineCommand.ExecuteAsync(null);

            vm.Versions.Should().ContainSingle("本地版本不能被一次失败的在线查询抹掉");
            vm.StatusText.Should().Be(before, "用户没主动查，失败不该抢状态栏");
            vm.StatusDetail.Should().BeNull("静默失败连悬停详情都不该留");
        }
        finally
        {
            composition.Dispose();
            await registry.CancelAllAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>固定返回一组版本的源（模拟"在线源只列当前发布版本"）。</summary>
    private sealed class FixedSource(params string[] versions) : IPackageSource
    {
        public string SourceId => "builtin.fixed";
        public PackageSourceKind Kind => PackageSourceKind.OneEnvApi;

        public ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
            => ValueTask.FromResult<IReadOnlyList<OnlineVersionItem>>(versions
                .Select(v => new OnlineVersionItem
                {
                    Version = v,
                    Url = "https://example.invalid/nginx-" + v + ".zip",
                    SourceId = SourceId,
                })
                .ToArray());
    }

    /// <summary>查询必失败的源（模拟离线/源不可达：自动加载必须静默）。</summary>
    private sealed class ThrowingSource : IPackageSource
    {
        public string SourceId => "builtin.throwing";
        public PackageSourceKind Kind => PackageSourceKind.OneEnvApi;

        public ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
            => throw new InvalidOperationException("源不可达");
    }

    // ---- 进度文案：百分比与字节（控件是纯计算，可直接断言） ----
    [Fact(DisplayName = "进度文案：有总量给「百分比 + 已收/总量」，无总量只说已收字节")]
    public void ProgressText_ShowsPercentAndBytes()
    {
        var withTotal = DownloadProgressControl.Compose(42, 44_000_000, 105_000_000);
        withTotal.Should().StartWith("42%");
        withTotal.Should().Contain("/", "要让用户看出还剩多少");

        DownloadProgressControl.Compose(0, 1024, -1).Should().Be("1 KB",
            "服务器没给 Content-Length 时不能编一个假百分比");
        DownloadProgressControl.Compose(0, 0, -1).Should().BeEmpty("没开始下载就不该有文案");
        DownloadProgressControl.Compose(0, 0, 0).Should().BeEmpty();
    }

    [Fact(DisplayName = "字节格式化：B 不带小数，KB 起保留一位")]
    public void FormatBytes_IsReadable()
    {
        DownloadProgressControl.FormatBytes(512).Should().Be("512 B");
        DownloadProgressControl.FormatBytes(1536).Should().Be(
            string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0:0.#} KB", 1.5));
        DownloadProgressControl.FormatBytes(-1).Should().Be("-");
    }

    // ---- 进度投递：跨线程合并，最后一次快照不能丢 ----

    [Fact(DisplayName = "进度投递：跨线程上报被合并，最后一次（Completed）不丢")]
    public async Task CoalescingProgress_Coalesces_And_KeepsLast()
    {
        // 显式传上下文而不是改线程的 ambient 上下文：后者会把 await 续体也排进这个没人泵的队列。
        var context = new RecordingSyncContext();
        var applied = new List<long>();
        var sink = new CoalescingProgress(p => applied.Add(p.ReceivedBytes), context);

        // 后台线程（真实下载的形状）：按块连续上报。
        await Task.Run(() =>
        {
            for (long i = 1; i <= 200; i++)
                sink.Report(new DownloadProgress { ReceivedBytes = i, TotalBytes = 200 });
        });

        applied.Should().BeEmpty("投递前不该在后台线程直接改绑定属性");
        context.Drain();

        applied.Should().NotBeEmpty();
        applied[^1].Should().Be(200, "最后一次快照丢失 = 进度条停在半路");
        applied.Should().HaveCountLessThan(200, "200 次回调必须被合并，否则消息泵会被刷满");
    }

    // 只记录 Post、由测试显式 Drain 的上下文（模拟 UI 线程的消息泵）。
    private sealed class RecordingSyncContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _posts = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_posts)
                _posts.Enqueue((d, state));
        }

        public void Drain()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) next;
                lock (_posts)
                {
                    if (_posts.Count == 0)
                        return;
                    next = _posts.Dequeue();
                }

                next.Callback(next.State);
            }
        }
    }
}