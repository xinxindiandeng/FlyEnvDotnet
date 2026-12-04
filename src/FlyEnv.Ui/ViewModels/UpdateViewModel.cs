using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 软件更新页视图模型（P8 界面 10）：检查更新 → 下载并更新 → 展示结果。
/// 网络检查/更新应用经委托注入（组合根绑定更新服务；未注入=占位能力，显示「已是最新」）。
/// 异步 + IsBusy 防重入；更新完成后提示「重启生效」，不自触发重启。
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private readonly Func<CancellationToken, Task<string?>>? _checkUpdate;
    private readonly Func<string, CancellationToken, Task<bool>>? _installUpdate;
    private readonly Func<string?>? _pendingVersion;

    /// <summary>当前版本。</summary>
    public string CurrentVersion { get; }

    /// <summary>可用版本（null=未检查/无新版本）。</summary>
    [ObservableProperty]
    private string? _availableVersion;

    /// <summary>更新状态文本。</summary>
    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>是否忙碌（防重入）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>是否有待重启版本（核心更新已落盘，重启生效）。</summary>
    [ObservableProperty]
    private bool _restartPending;

    /// <summary>待重启版本号。</summary>
    [ObservableProperty]
    private string? _restartPendingVersion;

    /// <summary>检查更新能力是否已接入（false=占位委托，自动检查 no-op）。</summary>
    public bool CanCheck => _checkUpdate is not null;

    /// <summary>
    /// 构造更新视图模型。
    /// </summary>
    /// <param name="checkUpdate">检查更新委托（返回可用版本；null=无更新）。</param>
    /// <param name="installUpdate">下载并更新委托（返回是否成功）。</param>
    /// <param name="pendingVersion">待重启版本提供器（null=无待定）。</param>
    public UpdateViewModel(
        Func<CancellationToken, Task<string?>>? checkUpdate = null,
        Func<string, CancellationToken, Task<bool>>? installUpdate = null,
        Func<string?>? pendingVersion = null)
    {
        _checkUpdate = checkUpdate;
        _installUpdate = installUpdate;
        _pendingVersion = pendingVersion;
        CurrentVersion = AppVersionInfo.Current;
        RefreshPending();
    }

    /// <summary>检查更新（网络请求；失败有提示不崩）。</summary>
    [RelayCommand]
    private async Task CheckAsync()
    {
        IsBusy = true;
        StatusText = UiStrings.UpdateChecking;
        try
        {
            if (_checkUpdate is null)
            {
                AvailableVersion = null;
                StatusText = UiStrings.UpdateLatest;
                return;
            }
            var available = await _checkUpdate(CancellationToken.None).ConfigureAwait(true);
            AvailableVersion = available;
            StatusText = available is null
                ? UiStrings.UpdateLatest
                : string.Format(CultureInfo.CurrentCulture, UiStrings.UpdateFound, available);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.UpdateCheckFailed, ex.Message);
        }
        finally { IsBusy = false; }
    }

    /// <summary>下载并更新（校验 → 落盘 restart-pending；成功后提示重启）。</summary>
    [RelayCommand]
    private async Task InstallAsync()
    {
        if (AvailableVersion is null)
        {
            StatusText = UiStrings.UpdateLatest;
            return;
        }
        IsBusy = true;
        StatusText = UiStrings.UpdateDownloading;
        try
        {
            if (_installUpdate is null)
            {
                StatusText = UiStrings.UpdateLatest;
                return;
            }
            var ok = await _installUpdate(AvailableVersion, CancellationToken.None).ConfigureAwait(true);
            StatusText = ok ? UiStrings.UpdateReady : UiStrings.UpdateFailedShort;
            RefreshPending();
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.UpdateFailed, ex.Message);
        }
        finally { IsBusy = false; }
    }

    // 刷新待重启标记（组合根注入 pendingVersion；null=无）。
    private void RefreshPending()
    {
        var pending = _pendingVersion?.Invoke();
        RestartPending = !string.IsNullOrEmpty(pending);
        RestartPendingVersion = pending;
    }
}
