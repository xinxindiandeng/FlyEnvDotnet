using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Sites;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.Utilities;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// phpMyAdmin 一键建站视图模型（扩展位 ext:phpmyadmin，MySQL 模块页页签）。
///
/// 对齐上游语义：上游把这个能力放在 MySQL 工具栏上，一个按钮完成
/// 「装 phpMyAdmin → 用已装 PHP 建一个站点 → 打开」。本项目拆成页内的两个动作
/// （安装 / 建站），因为下载是长任务、且失败原因不同要分别说出来。
///
/// 职责边界：这里只做「读已装清单 → 组装请求 → 调用例 → 说结果」。
/// 站点怎么校验/写 hosts/nginx -t 全在 SiteCoordinator；能不能建由
/// <see cref="PhpMyAdminSitePlanner"/> 判（纯函数，可单测）。
/// 不引用 Avalonia → 无显示环境可单测。
/// </summary>
public sealed partial class PhpMyAdminViewModel : ObservableObject
{
    /// <summary>phpMyAdmin 的"模块标识"（它不是模块，但包索引/源都按名字定位）。</summary>
    private static readonly ModuleFlag PmaFlag = new(PackageConventions.PhpMyAdminPackage);

    private readonly PackageManager _manager;
    private readonly ISiteCreator _creator;
    private readonly IPlatformInfo _platform;
    // 进度投递：下载在后台线程按块上报，合并后回 UI 线程（见 CoalescingProgress）。
    private readonly CoalescingProgress _progressSink;

    // 版本 → 解压目录（Refresh 时一次读全）。缓存而不是在选中时再查一次：
    // 选中回调是同步的，异步重查只能变成"发出去不管"，那是 A14 明令禁止的 fire-and-forget。
    private readonly Dictionary<string, string> _dirs = new(StringComparer.Ordinal);

    /// <summary>已安装的 phpMyAdmin 版本（降序）。</summary>
    public ObservableCollection<string> InstalledVersions { get; } = new();

    /// <summary>已安装的 PHP 版本（降序）。</summary>
    public ObservableCollection<string> PhpVersions { get; } = new();

    /// <summary>选中的 phpMyAdmin 版本。</summary>
    [ObservableProperty]
    private string? _selectedVersion;

    /// <summary>选中的 PHP 版本（建站必选）。</summary>
    [ObservableProperty]
    private string? _selectedPhpVersion;

    /// <summary>站点域名。</summary>
    [ObservableProperty]
    private string _domain = PhpMyAdminSitePlanner.DefaultDomain;

    /// <summary>Web 端口。</summary>
    [ObservableProperty]
    private int _port = PhpMyAdminSitePlanner.DefaultPort;

    /// <summary>跳过 hosts 写入（无管理员权限时用；域名需自行解析）。</summary>
    [ObservableProperty]
    private bool _skipHosts;

    /// <summary>状态文本（成功结果；失败时只放本地化前缀 + 错误码）。</summary>
    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>
    /// 失败详情（诊断正文）：状态栏不承载中文长诊断，正文挂悬停提示并落日志。
    /// 没有正文时为 null（空字符串会弹出空白提示框）。
    /// </summary>
    [ObservableProperty]
    private string? _statusDetail;

    /// <summary>根目录展示文本（已装版本的解压目录）。</summary>
    [ObservableProperty]
    private string _rootLabel = string.Empty;

    /// <summary>是否已安装 phpMyAdmin（决定"创建站点"是否可用）。</summary>
    [ObservableProperty]
    private bool _hasInstalled;

    /// <summary>是否已安装 PHP（没有 PHP 就没法建 phpMyAdmin 站点）。</summary>
    [ObservableProperty]
    private bool _hasPhp;

    /// <summary>忙碌标记（安装/建站期间禁用按钮，防重复点击）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>下载进度百分比（0-100）。</summary>
    [ObservableProperty]
    private int _progressPercent;

    /// <summary>已接收字节数。</summary>
    [ObservableProperty]
    private long _receivedBytes;

    /// <summary>总字节数（未知时为 -1）。</summary>
    [ObservableProperty]
    private long _totalBytes = -1;

    /// <summary>是否正在下载（决定进度区是否出现）。</summary>
    [ObservableProperty]
    private bool _isDownloading;

    /// <summary>进度区是否可见：正在下，或刚下完还留着 100% 的结果。</summary>
    public bool IsProgressVisible => IsDownloading || ProgressPercent > 0;

    /// <summary>进度条是否走不确定态（总量未知时百分比恒为 0）。</summary>
    public bool IsProgressIndeterminate => IsDownloading && TotalBytes <= 0;

    /// <summary>构造 VM。</summary>
    /// <param name="manager">软件包管理器（读已装清单、拉版本、安装）。</param>
    /// <param name="creator">建站接缝（正式实现直连 SiteCoordinator）。</param>
    /// <param name="platform">平台信息（构造包标识用）。</param>
    public PhpMyAdminViewModel(PackageManager manager, ISiteCreator creator, IPlatformInfo platform)
    {
        _manager = manager;
        _creator = creator;
        _platform = platform;
        _progressSink = new CoalescingProgress(ApplyProgress);
    }

    /// <summary>当前选中版本对应的解压目录（未装 → null）。</summary>
    internal string? SelectedExtractDir { get; private set; }

    /// <summary>刷新已装版本清单（phpMyAdmin + PHP），并给出可操作的缺失提示。</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var pma = await _manager.ListAsync(PmaFlag, CancellationToken.None).ConfigureAwait(true);
            _dirs.Clear();
            Fill(InstalledVersions, pma, _dirs);
            SelectedVersion ??= InstalledVersions.FirstOrDefault();
            HasInstalled = InstalledVersions.Count > 0;
            UpdateExtractDir(SelectedVersion);

            var php = await _manager.ListAsync(ModuleFlags.Php, CancellationToken.None).ConfigureAwait(true);
            Fill(PhpVersions, php, null);
            SelectedPhpVersion ??= PhpVersions.FirstOrDefault();
            HasPhp = PhpVersions.Count > 0;

            // 缺失状态优先说"先装什么"，都齐全才回到就绪文案。
            StatusText = !HasInstalled ? UiStrings.PmaNoInstalled
                : !HasPhp ? UiStrings.PmaNoPhp
                : UiStrings.StatusReady;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>安装最新版 phpMyAdmin（在线源 → 下载 → 解压 → 登记）。</summary>
    [RelayCommand]
    private async Task InstallAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        IsDownloading = true;
        ProgressPercent = 0;
        ReceivedBytes = 0;
        TotalBytes = -1;
        StatusText = UiStrings.PmaInstalling;
        try
        {
            var versions = await _manager.FetchVersionsAsync(PmaFlag, _platform, CancellationToken.None)
                .ConfigureAwait(true);
            var latest = versions.FirstOrDefault();
            if (latest is null)
            {
                StatusText = UiStrings.PmaNoVersions;
                return;
            }
            var result = await _manager.InstallAsync(latest, PmaFlag, _platform, _progressSink, CancellationToken.None)
                .ConfigureAwait(true);
            StatusText = result.Succeeded
                ? string.Format(CultureInfo.CurrentCulture, UiStrings.PmaInstalled, latest.Version)
                : string.Format(CultureInfo.CurrentCulture, UiStrings.PmaInstallFailed,
                    result.Error ?? UiStrings.StatusReady);
        }
        finally
        {
            IsDownloading = false;
            IsBusy = false;
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>用已装 phpMyAdmin + 选中 PHP 版本建站（域名/端口/是否写 hosts 由页内输入决定）。</summary>
    [RelayCommand]
    private async Task CreateSiteAsync()
    {
        if (IsBusy)
            return;

        var plan = PhpMyAdminSitePlanner.Plan(SelectedExtractDir, SelectedPhpVersion, Domain, Port);
        if (!plan.Succeeded || plan.Spec is null)
        {
            // 计划消息是「可直接展示的用户指引」（先装 phpMyAdmin / 先装 PHP 并给出下一步），
            // 不是诊断正文——这类短句照常显示：把可执行的下一步藏进悬停反而更难用。
            // 与 FailureText 的分界：ErrorEnvelope.Message 是诊断（隐藏），计划消息是指引（显示）。
            StatusText = plan.ErrorMessage ?? UiStrings.PmaCreateFailed;
            StatusDetail = null;
            return;
        }

        IsBusy = true;
        try
        {
            // config.inc.php 由 SiteCoordinator 在创建时按官方包布局补全（CLI/桌面同路径）。
            var result = await _creator.CreateAsync(plan.Spec, SkipHosts, CancellationToken.None).ConfigureAwait(true);
            if (result.Succeeded)
            {
                StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.PmaCreated, plan.Spec.Name, plan.Spec.Port);
                StatusDetail = null;
            }
            else if (result.Error?.Code.Code == "app.site.exists")
            {
                // 站点已在：上游 TaskAddPhpMyAdminSite 直接 resolve（"已经做过了"），不算失败。
                // 这里也不走 FailureText：那会把一个正常结果渲染成「创建失败：app.site.exists」，
                // 用户只会以为是 bug（2026-12-08 同名建站改为拒绝后新增的分支）。
                StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.PmaExists, plan.Spec.Name);
                StatusDetail = null;
            }
            else
            {
                (StatusText, StatusDetail) = FailureText.Describe(UiStrings.PmaCreateFailed, result.Error);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>版本切换时同步解压目录（页面绑定 SelectedVersion 后自动走这里）。</summary>
    partial void OnSelectedVersionChanged(string? value) => UpdateExtractDir(value);

    // 版本 → 解压目录 → 根目录展示文本（纯查表，无 IO）。
    private void UpdateExtractDir(string? version)
    {
        SelectedExtractDir = version is not null && _dirs.TryGetValue(version, out var dir) ? dir : null;
        RootLabel = SelectedExtractDir is null
            ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, UiStrings.PmaRoot, SelectedExtractDir);
    }

    // 已装条目 → 版本列表（语义版本降序）+ 版本→解压目录表（dirs 为 null 时只填列表）；同版本只留一条。
    private static void Fill(
        ObservableCollection<string> target, IReadOnlyList<PackageIndexEntry> entries,
        Dictionary<string, string>? dirs)
    {
        var installed = entries.Where(e => e.State == PackageState.Installed).ToArray();
        if (dirs is not null)
        {
            foreach (var e in installed)
                dirs[e.Identity.Version] = e.ExtractDir;
        }

        target.Clear();
        foreach (var v in installed.Select(e => e.Identity.Version)
                     .Distinct(StringComparer.Ordinal)
                     .OrderByDescending(v => v, SemVersionComparer.Instance))
            target.Add(v);
    }

    // 在 UI 线程应用一份下载进度快照。
    private void ApplyProgress(DownloadProgress value)
    {
        ReceivedBytes = value.ReceivedBytes;
        TotalBytes = value.TotalBytes;
        ProgressPercent = value.Percent;
    }

    // 派生属性不会跟着字段一起通知（源生成器只通知字段本身）。
    partial void OnProgressPercentChanged(int value) => OnPropertyChanged(nameof(IsProgressVisible));

    partial void OnIsDownloadingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsProgressVisible));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
    }

    partial void OnTotalBytesChanged(long value) => OnPropertyChanged(nameof(IsProgressIndeterminate));
}
