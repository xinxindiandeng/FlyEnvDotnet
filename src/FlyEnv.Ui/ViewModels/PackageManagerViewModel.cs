using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Packages;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 包管理视图模型（X4 / A16）。
/// 绑定单个模块的版本查询与安装流程；进度经 IProgress 推送给进度条（实时刷新）。
/// 依赖 Application.PackageManager（组合根注入，P5 依赖倒置）；文案统一引用 UiStrings 字典。
/// </summary>
public sealed partial class PackageManagerViewModel : ObservableObject, IProgress<DownloadProgress>
{
    private readonly PackageManager _manager;
    private readonly IPlatformInfo _platform;
    private readonly ModuleFlag _flag;
    private readonly string _downloadsDir;
    // 不受信来源安装前确认钩子（组合根注入 MessageDialog；测试不传=null=自动放行，保持现有用例零改动）。
    private readonly Func<string, Task<bool>>? _confirmUntrusted;

    /// <summary>在线版本列表（刷新后填充；含本地源 local.dir 版本）。</summary>
    [ObservableProperty]
    private ObservableCollection<OnlineVersionItem> _versions = new();

    /// <summary>当前选中待安装版本。</summary>
    [ObservableProperty]
    private OnlineVersionItem? _selectedVersion;

    /// <summary>下载进度百分比（0-100），绑定进度条。</summary>
    [ObservableProperty]
    private int _progressPercent;

    /// <summary>状态文本（查询/下载/安装结果）。</summary>
    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>是否忙碌（禁用按钮）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>本地包目录（downloads；供 UI 提示放置位置）。</summary>
    public string DownloadsDir => _downloadsDir;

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
    }

    /// <summary>刷新该模块在线版本（合并多源），并对照包索引标注已下载/已安装状态。</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusFetching, _flag.Name);
        try
        {
            var items = await _manager.FetchVersionsAsync(_flag, _platform, CancellationToken.None);
            Versions = new ObservableCollection<OnlineVersionItem>(AnnotateStates(items, await QueryStatesAsync(CancellationToken.None)));
            // 空结果：明确引导（在线源不可达时，本地包目录/导入是唯一来源）。
            StatusText = items.Count == 0
                ? string.Format(CultureInfo.CurrentCulture, UiStrings.PkgEmptyHint, _flag.Name, _downloadsDir)
                : string.Format(CultureInfo.CurrentCulture, UiStrings.StatusFetched, items.Count);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusFetchFailed, ex.Message);
        }
        finally
        {
            IsBusy = false;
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
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusImportFailed, ex.Message);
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
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusOpenFailed, ex.Message);
        }
    }

    /// <summary>安装选中版本（下载→校验→解压→登记）。</summary>
    [RelayCommand]
    private async Task InstallAsync()
    {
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
        ProgressPercent = 0;
        StatusText = UiStrings.StatusDownloading;
        try
        {
            var result = await _manager.InstallAsync(SelectedVersion, _flag, _platform, this, CancellationToken.None);
            StatusText = result.Succeeded
                ? string.Format(CultureInfo.CurrentCulture, UiStrings.StatusInstalled, result.ExtractDir)
                : string.Format(CultureInfo.CurrentCulture, UiStrings.StatusInstallFailed, result.Error);
            // 安装成功后刷新状态徽章（该版本转 Installed；进度条保持已满）。
            if (result.Succeeded)
            {
                // 先记住版本号：替换 Versions 集合时 ListBox 会把 SelectedVersion 置空，
                // 之后再读 SelectedVersion.Version 会抛 NRE，把"安装成功"误报成"安装异常"。
                var installedVersion = SelectedVersion.Version;
                var states = await QueryStatesAsync(CancellationToken.None);
                Versions = new ObservableCollection<OnlineVersionItem>(AnnotateStates(Versions, states));
                SelectedVersion = Versions.FirstOrDefault(v => v.Version == installedVersion);
            }
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusInstallError, ex.Message);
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
    private static IEnumerable<OnlineVersionItem> AnnotateStates(
        IEnumerable<OnlineVersionItem> items, IDictionary<string, PackageState> states)
        => items.Select(i => states.TryGetValue(i.Version, out var s) ? i with { State = s } : i);

    // IProgress<DownloadProgress>：推送进度到进度条（X4 实时刷新）。
    void IProgress<DownloadProgress>.Report(DownloadProgress value)
    {
        ProgressPercent = value.Percent;
        if (value.Completed)
            StatusText = UiStrings.StatusExtracting;
        else if (value.Error is not null)
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusDownloadError, value.Error);
    }
}
