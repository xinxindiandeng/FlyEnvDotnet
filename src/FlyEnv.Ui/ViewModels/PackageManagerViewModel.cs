using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.Utilities;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 包管理视图模型（X4 / A16）。
/// 绑定单个模块的版本查询与安装流程；进度经 IProgress 推送给进度条（实时刷新）。
/// 依赖 Application.PackageManager（组合根注入，P5 依赖倒置）；文案统一引用 UiStrings 字典。
/// </summary>
public sealed partial class PackageManagerViewModel : ObservableObject, IProgress<DownloadProgress>
{
    /// <summary>
    /// 本地已有版本的来源标识。用 builtin 前缀是刻意的：这些包是本程序下载并校验过、
    /// 或用户主动导入的，再走一次「不受信来源」确认只会打断安装。
    /// </summary>
    private const string LocalSourceId = PackageConventions.SourceIdPrefixBuiltin + "local";

    private readonly PackageManager _manager;
    private readonly IPlatformInfo _platform;
    private readonly ModuleFlag _flag;
    private readonly string _downloadsDir;
    // 不受信来源安装前确认钩子（组合根注入 MessageDialog；测试不传=null=自动放行，保持现有用例零改动）。
    private readonly Func<string, Task<bool>>? _confirmUntrusted;
    // 进度投递：后台线程按块上报 → 合并后回 UI 线程（见 CoalescingProgress）。
    private readonly CoalescingProgress _progressSink;
    // 在线列表是否已拉过（同一页面实例只自动拉一次；用户点「刷新」不受限）。
    private bool _onlineFetched;

    /// <summary>在线版本列表（刷新后填充；含本地源 local.dir 版本）。</summary>
    [ObservableProperty]
    private ObservableCollection<OnlineVersionItem> _versions = new();

    /// <summary>当前选中待安装版本。</summary>
    [ObservableProperty]
    private OnlineVersionItem? _selectedVersion;

    /// <summary>下载进度百分比（0-100），绑定进度条。</summary>
    [ObservableProperty]
    private int _progressPercent;

    /// <summary>已接收字节数（进度文案用）。</summary>
    [ObservableProperty]
    private long _receivedBytes;

    /// <summary>总字节数（未知时为 -1：服务器没给 Content-Length 时进度条走不确定态）。</summary>
    [ObservableProperty]
    private long _totalBytes = -1;

    /// <summary>是否正在下载（决定进度区是否出现；装完后保留 100% 不闪没）。</summary>
    [ObservableProperty]
    private bool _isDownloading;

    /// <summary>进度区是否可见：开始下载，或刚下完还留着 100% 的结果。</summary>
    public bool IsProgressVisible => IsDownloading || ProgressPercent > 0;

    /// <summary>进度条是否走不确定态（总量未知时百分比永远是 0，画成 0% 会像卡死）。</summary>
    public bool IsProgressIndeterminate => IsDownloading && TotalBytes <= 0;

    /// <summary>「安装」按钮是否显示：选中项不是"已安装"时都能装（含未选中）。</summary>
    public bool CanInstall => SelectedVersion?.State != PackageState.Installed;

    /// <summary>「卸载」按钮是否显示：只有已安装的版本能卸。</summary>
    public bool CanUninstall => SelectedVersion?.State == PackageState.Installed;

    /// <summary>状态文本（查询/下载/安装结果）。</summary>
    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>
    /// 失败详情（诊断正文）：状态栏只放本地化前缀 + 错误码，正文挂悬停提示。
    /// 没有正文时为 null（空字符串会弹出空白提示框）。
    /// </summary>
    [ObservableProperty]
    private string? _statusDetail;

    /// <summary>悬停提示用：详情为空时给 null——空字符串会弹出空白提示框。</summary>
    public string? StatusDetailTip => string.IsNullOrEmpty(StatusDetail) ? null : StatusDetail;

    /// <summary>是否忙碌（禁用按钮）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>本地包目录（downloads；供 UI 提示放置位置）。</summary>
    public string DownloadsDir => _downloadsDir;

    /// <summary>
    /// 空列表占位文案：「正在获取版本」与「没有版本」必须分开说。
    /// 原版也是这么区分的——把"正在查"显示成"没有"，用户会以为源里真的没东西。
    /// </summary>
    public string EmptyText => IsBusy
        ? string.Format(CultureInfo.CurrentCulture, UiStrings.StatusFetching, _flag.Name)
        : UiStrings.PkgNoVersions;

    /// <summary>构造模块包管理视图模型。</summary>
    /// <param name="manager">软件包管理器。</param>
    /// <param name="platform">平台信息。</param>
    /// <param name="flag">目标模块标识。</param>
    /// <param name="downloadsDir">本地包目录（downloads；导入/打开目录）。</param>
    /// <param name="confirmUntrusted">不受信来源安装前确认钩子；null=自动放行（测试默认不禁用）。</param>
    public PackageManagerViewModel(PackageManager manager, IPlatformInfo platform, ModuleFlag flag, string downloadsDir,
        Func<string, Task<bool>>? confirmUntrusted = null)
    {
        _manager = manager;
        _platform = platform;
        _flag = flag;
        _downloadsDir = downloadsDir;
        _confirmUntrusted = confirmUntrusted;
        _progressSink = new CoalescingProgress(ApplyProgress);

        // 本地优先：进页面就把「已下载 / 已安装」的版本列出来，不等网络。
        // 暴露成可等待任务（而不是 fire-and-forget）——否则"构造后立刻断言"会和它赛跑，随机红。
        LoadCompleted = LoadLocalAsync();
    }

    /// <summary>本地状态载入任务（构造即启动；刷新/安装前会先等它，避免两个任务抢着写 <see cref="Versions"/>）。</summary>
    public Task LoadCompleted { get; }

    /// <summary>
    /// 复制文本的接缝（View 挂载时注入剪贴板；null=不提供复制）。
    /// <para>
    /// 为什么不是构造参数：这个 VM 在页面装配时由宿主构造，那一刻还没有 TopLevel/剪贴板；
    /// 而 VM 又不许引用 Avalonia（否则无显示环境下无法单测）。留一个可后置注入的委托最省事。
    /// </para>
    /// </summary>
    public Func<string, Task>? CopyText { get; set; }

    /// <summary>
    /// 只读本地索引，把已下载/已安装的版本列出来（**不发网络请求**）。
    /// <para>
    /// 为什么要有这一步：以前包管理页打开是一片空白，必须点「刷新」等一次在线查询，
    /// 离线或源不可达时更是只能看空列表——而用户其实早就装好了。本地索引是毫秒级的，
    /// 没有理由让它排在网络后面。
    /// </para>
    /// </summary>
    private async Task LoadLocalAsync()
    {
        try
        {
            var entries = await _manager.ListAsync(_flag, CancellationToken.None).ConfigureAwait(true);
            var local = BuildLocalItems(entries);
            if (local.Count == 0)
                return; // 本地什么都没有：保持"就绪"，让用户自己决定要不要查在线源

            Versions = new ObservableCollection<OnlineVersionItem>(local);
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusFetched, local.Count);
        }
        catch (Exception)
        {
            // 本地索引读失败不该把页面变成"不可用"：在线刷新这条路仍然能走。
            StatusText = UiStrings.StatusReady;
        }
    }

    // 包索引条目 → 版本项（同版本多条时以状态更高者为准：Installed 覆盖 Downloaded）。
    // 排序用语义版本而不是字符串序：1.9 与 1.10 用字符串比会把"新版本"排到后面（上游同样按版本序排）。
    private static List<OnlineVersionItem> BuildLocalItems(IReadOnlyList<PackageIndexEntry> entries)
        => entries
            .Where(e => e.State is PackageState.Downloaded or PackageState.Installed)
            .GroupBy(e => e.Identity.Version, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(e => e.State).First())
            .OrderByDescending(e => e.Identity.Version, SemVersionComparer.Instance)
            .Select(e => new OnlineVersionItem
            {
                Version = e.Identity.Version,
                // 保留原始下载地址（本地 zip 被删掉时还能回退重下）；没有地址的才退回 file://。
                Url = !string.IsNullOrWhiteSpace(e.Url)
                    ? e.Url
                    : e.ZipPath.Length > 0 ? new Uri(System.IO.Path.GetFullPath(e.ZipPath)).AbsoluteUri : string.Empty,
                SourceId = LocalSourceId,
                State = e.State,
            })
            .ToList();

    // 在线列表 + 本地独有的版本。
    // 为什么必须合并：在线源只列它当前发布的版本——用户装着的旧版本可能已经下架，
    // 若刷新后把它从列表里抹掉，用户会以为"我的安装没了"（服务页却还在用这个版本）。
    private static List<OnlineVersionItem> MergeWithLocal(
        IReadOnlyList<OnlineVersionItem> online, IReadOnlyList<PackageIndexEntry> entries)
    {
        var local = BuildLocalItems(entries);
        var byVersion = local.ToDictionary(l => l.Version, StringComparer.OrdinalIgnoreCase);

        var merged = online
            .Select(i => byVersion.TryGetValue(i.Version, out var hit) ? i with { State = hit.State } : i)
            .ToList();

        var known = merged.Select(i => i.Version).ToHashSet(StringComparer.OrdinalIgnoreCase);
        merged.AddRange(local.Where(l => !known.Contains(l.Version)));
        // 合并后统一按版本降序：在线源给的顺序不可控（有的升序、有的按发布时间），
        // 用户看到的列表必须是"最新的在最上面"，否则每次刷新顺序都可能变。
        merged.Sort((x, y) => SemVersionComparer.Instance.Compare(y.Version, x.Version));
        return merged;
    }

    // 已下载好的包：安装时直接把本地 zip 交给 PackageManager，跳过网络。
    // 为什么不靠 DownloadService 的"复用已有文件"：那条路要求请求带期望哈希，
    // 而这里的哈希只在包索引里、下载请求并不携带——不显式复用就会把几百 MB 重下一遍。
    private async Task<string?> ResolveLocalPackageAsync(string version, CancellationToken ct)
    {
        var entries = await _manager.ListAsync(_flag, ct).ConfigureAwait(true);
        var entry = entries.FirstOrDefault(e =>
            string.Equals(e.Identity.Version, version, StringComparison.OrdinalIgnoreCase)
            && e.State is PackageState.Downloaded or PackageState.Installed
            && !string.IsNullOrWhiteSpace(e.ZipPath)
            && System.IO.File.Exists(e.ZipPath));
        return entry?.ZipPath;
    }

    /// <summary>刷新该模块在线版本（合并多源），并对照包索引标注已下载/已安装状态。</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        // 先等本地载入结束：两个任务都在写 Versions，谁后完成谁说了算——不排序就是随机覆盖。
        await LoadCompleted.ConfigureAwait(true);
        _onlineFetched = true; // 用户已经手动拉过，自动加载不必再来一次
        IsBusy = true;
        StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusFetching, _flag.Name);
        try
        {
            var items = await _manager.FetchVersionsAsync(_flag, _platform, CancellationToken.None);
            var entries = await _manager.ListAsync(_flag, CancellationToken.None).ConfigureAwait(true);
            var merged = MergeWithLocal(items, entries);
            Versions = new ObservableCollection<OnlineVersionItem>(merged);
            // 空结果才给引导（在线源不可达时，本地包目录/导入是唯一来源）；
            // 计数用合并后的条数——本地版本也是用户能看见、能操作的行。
            StatusText = merged.Count == 0
                ? string.Format(CultureInfo.CurrentCulture, UiStrings.PkgEmptyHint, _flag.Name, _downloadsDir)
                : string.Format(CultureInfo.CurrentCulture, UiStrings.StatusFetched, merged.Count);
            StatusDetail = null; // 上一次失败的悬停正文要跟着消失，否则会挂在成功文案上误导人
        }
        catch (Exception ex)
        {
            // 状态栏只放「查询失败：unknown」，异常正文进详情与日志（见 FailureText）。
            (StatusText, StatusDetail) = FailureText.FromException(UiStrings.StatusFetchFailed, ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 进页面时**静默**拉一次在线版本（对齐原版：不用点「刷新」）。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="RefreshAsync"/> 的区别只在"打扰程度"：
    /// ① 同一页面实例只拉一次（<c>_onlineFetched</c>），切页签回来不重复请求；
    /// ② 失败保持静默——本地列表已经可见，把"在线源不可达"糊到状态栏会让人以为本地也坏了；
    /// ③ 不置 IsBusy（用户仍可立刻安装本地版本）。
    /// 由 View 在挂载时触发，而不是构造里发起：构造保持零网络，单测才好断言。
    /// </remarks>
    [RelayCommand]
    private async Task LoadOnlineAsync()
    {
        if (_onlineFetched || IsBusy)
            return;

        await LoadCompleted.ConfigureAwait(true);
        _onlineFetched = true; // 先置位：并发触发（切页签）不重复请求
        try
        {
            var items = await _manager.FetchVersionsAsync(_flag, _platform, CancellationToken.None).ConfigureAwait(true);
            var entries = await _manager.ListAsync(_flag, CancellationToken.None).ConfigureAwait(true);
            var merged = MergeWithLocal(items, entries);
            if (merged.Count == 0)
                return; // 在线源没有版本：保留本地结果与文案，不覆盖成"空"

            Versions = new ObservableCollection<OnlineVersionItem>(merged);
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusFetched, merged.Count);
        }
        catch (Exception)
        {
            // 静默：自动加载失败不该抢状态栏（用户没主动要求这次查询）。
        }
    }

    /// <summary>
    /// 复制某个版本的下载地址（对齐原版：点库名就把地址放进剪贴板，便于贴进浏览器或下载器）。
    /// </summary>
    /// <remarks>
    /// 剪贴板是 Avalonia 的能力，VM 只收一个委托：直接引用 Avalonia 会让这个 VM
    /// 在无显示环境下无法单测（本项目的 ViewModel 一律不引用 UI 框架）。
    /// </remarks>
    /// <param name="item">目标版本项（取它的 Url）。</param>
    [RelayCommand]
    private async Task CopyUrlAsync(OnlineVersionItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Url) || CopyText is null)
            return;

        try
        {
            await CopyText(item.Url).ConfigureAwait(true);
            StatusText = UiStrings.StatusCopiedUrl;
            StatusDetail = null;
        }
        catch (Exception ex)
        {
            // 剪贴板可能被其它进程占用：不打断当前操作，正文只进日志。
            Serilog.Log.Warning(ex, "[ui] 复制下载地址失败");
        }
    }

    /// <summary>导入本地服务包（复制 zip 到 downloads → 刷新；本地源 local.dir 随即列出）。</summary>
    /// <param name="path">本地 zip 路径。</param>
    [RelayCommand]
    private async Task ImportLocalPackageAsync(string? path)
    {
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
        {
            StatusText = UiStrings.StatusImportMissing;
            return;
        }
        try
        {
            System.IO.Directory.CreateDirectory(_downloadsDir);
            var fileName = System.IO.Path.GetFileName(path);
            var target = System.IO.Path.Combine(_downloadsDir, fileName);
            // 重名加序号避免覆盖已有包（同一版本包保留最新）。
            var i = 1;
            while (System.IO.File.Exists(target))
            {
                var stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
                var ext = System.IO.Path.GetExtension(fileName);
                target = System.IO.Path.Combine(_downloadsDir, $"{stem} ({i++}){ext}");
            }
            // 异步复制：安装包动辄上百 MB（mysql/nginx/postgres），同步 File.Copy 会把界面冻住数秒。
            await using (var source = new System.IO.FileStream(
                path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read,
                81920, System.IO.FileOptions.Asynchronous))
            await using (var dest = new System.IO.FileStream(
                target, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None,
                81920, System.IO.FileOptions.Asynchronous))
            {
                await source.CopyToAsync(dest).ConfigureAwait(true);
            }
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusImported, System.IO.Path.GetFileName(target));
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            (StatusText, StatusDetail) = FailureText.FromException(UiStrings.StatusImportFailed, ex);
        }
    }

    /// <summary>打开本地包目录（downloads；系统文件管理器）。</summary>
    [RelayCommand]
    private void OpenDownloadsDir()
    {
        try
        {
            System.IO.Directory.CreateDirectory(_downloadsDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _downloadsDir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            (StatusText, StatusDetail) = FailureText.FromException(UiStrings.StatusOpenFailed, ex);
        }
    }

    /// <summary>安装选中版本（下载→校验→解压→登记）。</summary>
    [RelayCommand]
    private async Task InstallAsync()
    {
        // 本地载入会替换 Versions（替换集合会把 SelectedVersion 置空），先等它结束再读选中项。
        await LoadCompleted.ConfigureAwait(true);

        if (SelectedVersion is null)
        {
            StatusText = UiStrings.StatusSelectFirst;
            return;
        }

        // 安全边界：自定义（不受信）源在本轮无 OS 沙箱前需用户显式确认（受信内置源直接放行）。
        if (_confirmUntrusted is not null
            && SourceTrust.RequiresUntrustedConfirm(SelectedVersion.SourceId)
            && !await _confirmUntrusted(SelectedVersion.SourceId).ConfigureAwait(true))
        {
            StatusText = UiStrings.StatusCancelled;
            return;
        }

        IsBusy = true;
        IsDownloading = true;
        ProgressPercent = 0;
        ReceivedBytes = 0;
        TotalBytes = -1;
        StatusText = UiStrings.StatusDownloading;
        try
        {
            // 已下载过就装本地那份：不走网络、也不重新校验几百 MB 的 SHA256。
            var localZip = await ResolveLocalPackageAsync(SelectedVersion.Version, CancellationToken.None)
                .ConfigureAwait(true);
            var result = await _manager.InstallAsync(
                    SelectedVersion, _flag, _platform, this, CancellationToken.None, localZip)
                .ConfigureAwait(true);
            // 安装成功后刷新状态徽章（该版本转 Installed；进度条保持已满）。
            if (result.Succeeded)
            {
                StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusInstalled, result.ExtractDir);
                StatusDetail = null; // 上一次失败的悬停正文别挂在成功文案上
                // 先记住版本号：替换 Versions 集合时 ListBox 会把 SelectedVersion 置空，
                // 之后再读 SelectedVersion.Version 会抛 NRE，把"安装成功"误报成"安装异常"。
                var installedVersion = SelectedVersion.Version;
                var states = await QueryStatesAsync(CancellationToken.None);
                Versions = new ObservableCollection<OnlineVersionItem>(AnnotateStates(Versions, states));
                SelectedVersion = Versions.FirstOrDefault(v => v.Version == installedVersion);
            }
            else
            {
                // PackageInstallResult.Error 是裸字符串（不带错误码）：走 FromDetail，正文进详情与日志。
                (StatusText, StatusDetail) = FailureText.FromDetail(UiStrings.StatusInstallFailed, result.Error);
            }
        }
        catch (Exception ex)
        {
            (StatusText, StatusDetail) = FailureText.FromException(UiStrings.StatusInstallError, ex);
        }
        finally
        {
            IsDownloading = false;
            IsBusy = false;
        }
    }

    /// <summary>
    /// 卸载选中的已安装版本（删解压目录 + 移索引；下载缓存保留，重装不必再下一遍）。
    /// </summary>
    /// <remarks>
    /// 对齐原版：版本行上的按钮按状态在「安装 / 卸载」之间切换，而不是只能装不能删。
    /// 没有做原版那种「输入 Force Delete 才执行」的强确认——删除范围被 ManagedVersionPath
    /// 限制在托管目录内，最坏结果是重装一次（zip 还在），不值得每次卸载都让用户打字。
    /// </remarks>
    [RelayCommand]
    private async Task UninstallAsync()
    {
        await LoadCompleted.ConfigureAwait(true);

        var target = SelectedVersion;
        if (target is null)
        {
            StatusText = UiStrings.StatusSelectFirst;
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _manager.UninstallAsync(
                    PackageManager.BuildIdentity(_flag, target.Version, _platform), CancellationToken.None)
                .ConfigureAwait(true);

            if (!result.Succeeded)
            {
                (StatusText, StatusDetail) = FailureText.Describe(UiStrings.StatusUninstallFailed, result.Error);
                return;
            }

            StatusText = UiStrings.StatusUninstalled;
            StatusDetail = null;
            // 状态徽章要跟着消失：这里必须"清空缺失项"，否则已卸版本还挂着 Installed 徽章。
            var states = await QueryStatesAsync(CancellationToken.None);
            Versions = new ObservableCollection<OnlineVersionItem>(AnnotateStates(Versions, states, clearMissing: true));
            // 换集合后要把选中项重新指到新对象上：旧对象仍带着 Installed 状态，
            // 留着它会让「卸载」按钮继续显示（无 ListBox 的环境下 SelectionChanged 不会帮你清）。
            SelectedVersion = Versions.FirstOrDefault(v => v.Version == target.Version);
        }
        catch (Exception ex)
        {
            (StatusText, StatusDetail) = FailureText.FromException(UiStrings.StatusUninstallFailed, ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // 查询本模块本地包状态（版本 → 展示态；未登记=null）。
    // 仅取 Downloaded/Installed 两种徽章态（Failed/Downloading 不展示，避免误导）。
    private async Task<IDictionary<string, PackageState>> QueryStatesAsync(CancellationToken ct)
    {
        var entries = await _manager.ListAsync(_flag, ct).ConfigureAwait(true);
        return entries
            .Where(e => e.State is PackageState.Downloaded or PackageState.Installed)
            .GroupBy(e => e.Identity.Version)
            .ToDictionary(g => g.Key, g => g.Max(e => e.State)); // Installed 覆盖 Downloaded
    }

    // 用本地状态标注在线版本项（保守保留列表顺序与来源字段）。
    // clearMissing=true 用于卸载后：索引里已经没有这个版本了，必须把旧徽章抹掉。
    private static IEnumerable<OnlineVersionItem> AnnotateStates(
        IEnumerable<OnlineVersionItem> items, IDictionary<string, PackageState> states, bool clearMissing = false)
        => items.Select(i => states.TryGetValue(i.Version, out var s)
            ? i with { State = s }
            : clearMissing ? i with { State = null } : i);

    // IProgress<DownloadProgress>：交给适配器合并后回 UI 线程（见 CoalescingProgress）。
    void IProgress<DownloadProgress>.Report(DownloadProgress value) => _progressSink.Report(value);

    // 在 UI 线程应用一份进度快照。
    private void ApplyProgress(DownloadProgress value)
    {
        ReceivedBytes = value.ReceivedBytes;
        TotalBytes = value.TotalBytes;
        ProgressPercent = value.Percent;
        if (value.Completed)
            StatusText = UiStrings.StatusExtracting;
        // 下载器回传的是裸字符串：状态栏给通用语，正文进详情与日志。
        else if (value.Error is not null)
            (StatusText, StatusDetail) = FailureText.FromDetail(UiStrings.StatusDownloadError, value.Error);
    }

    // 派生属性不会跟着字段一起通知（源生成器只通知字段本身）。
    partial void OnProgressPercentChanged(int value) => OnPropertyChanged(nameof(IsProgressVisible));

    partial void OnIsDownloadingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsProgressVisible));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
    }

    partial void OnTotalBytesChanged(long value) => OnPropertyChanged(nameof(IsProgressIndeterminate));

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(EmptyText));

    partial void OnStatusDetailChanged(string? value) => OnPropertyChanged(nameof(StatusDetailTip));

    // 选中项变了，「安装 / 卸载」哪个出现也跟着变（派生属性，源生成器不会自动通知）。
    partial void OnSelectedVersionChanged(OnlineVersionItem? value)
    {
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanUninstall));
    }
}
