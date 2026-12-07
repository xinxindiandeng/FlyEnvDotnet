using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 服务管理视图模型（X4 / P3 验收清单 8）。
/// 启停按钮（A3 仲裁入口）/状态灯数据（运行态）/日志入口（LogsDir tail）/
/// 配置入口（安装目录约定定位 conf/ini，等宽编辑）。
/// 决策：本类不引用 Avalonia（仅 MVVM 工具包）→ 可在无显示环境单测；
/// 事件订阅与 UI 线程 marshal 由 View 层负责（调 OnStatusChanged）。
/// ponytail: 配置编辑用 TKCode.Arc CodeEditor；语法高亮随编辑控件提供。
/// 日志/配置页签与文件定位辅助见 <c>ServiceManagementViewModel.Files.cs</c>。
/// </summary>
public sealed partial class ServiceManagementViewModel : ObservableObject
{
    private readonly ModuleRuntimeStore _moduleRuntime;
    private readonly IPackageStore _store;
    private readonly ModuleFlag _flag;
    private readonly string _logsDir;

    /// <summary>已安装版本列表（启动目标选择）。</summary>
    [ObservableProperty]
    private ObservableCollection<string> _installedVersions = new();

    /// <summary>当前选中待启动版本。</summary>
    [ObservableProperty]
    private string? _selectedVersion;

    /// <summary>运行态登记（null=未运行）；驱动状态灯与 PID/版本显示。</summary>
    [ObservableProperty]
    private ServiceRuntimeEntry? _runtime;

    /// <summary>操作状态文本（启停结果/错误）。</summary>
    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>
    /// 失败详情（诊断正文）：状态栏只放本地化前缀 + 错误码，正文挂悬停提示。
    /// 没有正文时为 null（空字符串会弹出空白提示框）。
    /// </summary>
    [ObservableProperty]
    private string? _statusDetail;

    /// <summary>是否忙碌（禁用启停按钮）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>配置文件路径（null=未定位到）。</summary>
    [ObservableProperty]
    private string? _configPath;

    /// <summary>配置文件内容（可编辑，保存写回）。</summary>
    [ObservableProperty]
    private string _configText = string.Empty;

    /// <summary>构造服务管理视图模型。</summary>
    /// <param name="runtime">模块运行态门面（组合根统一注入；A3 启停唯一入口）。</param>
    /// <param name="store">包索引存储（已安装版本查询/卸载）。</param>
    /// <param name="flag">目标模块标识。</param>
    /// <param name="logsDir">日志目录（R3）。</param>
    public ServiceManagementViewModel(
        ModuleRuntimeStore runtime, IPackageStore store, ModuleFlag flag, string logsDir)
    {
        _moduleRuntime = runtime;
        _store = store;
        _flag = flag;
        _logsDir = logsDir;
        // 初始运行态（启动对账后可能已有 Adopted 登记）。
        Runtime = _moduleRuntime.Runtime(flag);
    }

    /// <summary>
    /// 服务状态变更回调（View 层订阅 EventBus 后 marshal 到 UI 线程调用）。
    /// 仅处理本模块事件；Stopped → 运行态清空，其余 → 刷新登记。
    /// </summary>
    public void OnStatusChanged(ServiceStatusChanged e)
    {
        if (e.Flag != _flag)
            return;
        Runtime = e.State == ServiceRunState.Stopped ? null : _moduleRuntime.Runtime(_flag);
    }

    /// <summary>刷新已安装版本列表（包→服务联动：仅已安装可启动，验收清单 9）。</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var versions = await _moduleRuntime.InstalledVersionsAsync(_flag).ConfigureAwait(true);
            InstalledVersions = new ObservableCollection<string>(versions);
            SelectedVersion ??= InstalledVersions.FirstOrDefault();
            // 装好后再刷新：把旧的「暂无已安装版本」提示清掉，否则下拉已有版本、提示还挂着。
            if (versions.Count == 0)
                StatusText = UiStrings.StatusNoInstalled;
            else if (string.Equals(StatusText, UiStrings.StatusNoInstalled, StringComparison.Ordinal))
                StatusText = UiStrings.StatusReady;
        }
        finally { IsBusy = false; }
    }

    /// <summary>启动选中版本（经 A3 仲裁；失败上报真实状态）。</summary>
    [RelayCommand]
    private async Task StartAsync()
    {
        if (SelectedVersion is null)
        {
            StatusText = UiStrings.StatusSelectFirst;
            return;
        }
        await RunAsync(ct => _moduleRuntime.StartAsync(_flag, SelectedVersion, ct),
            UiStrings.StatusStarted, UiStrings.StatusStartFailed).ConfigureAwait(true);
    }

    /// <summary>停止服务（经 A3 仲裁；整树终止）。</summary>
    [RelayCommand]
    private async Task StopAsync()
    {
        await RunAsync(ct => _moduleRuntime.StopAsync(_flag, ct),
            UiStrings.StatusStopped, UiStrings.StatusStopFailed).ConfigureAwait(true);
    }

    /// <summary>重启服务（停 → 启选中版本；未运行等同启动）。</summary>
    [RelayCommand]
    private async Task RestartAsync()
    {
        if (Runtime is null)
        {
            await StartAsync().ConfigureAwait(true);
            return;
        }
        IsBusy = true;
        try
        {
            var stop = await _moduleRuntime.StopAsync(_flag).ConfigureAwait(true);
            if (!stop.Succeeded)
            {
                (StatusText, StatusDetail) = FailureText.Describe(UiStrings.StatusStopFailed, stop.Error);
                return;
            }
            Runtime = null;
            await StartAsync().ConfigureAwait(true);
        }
        finally { IsBusy = false; }
    }

    /// <summary>打开安装目录（运行态 InstallPath；未运行回退最新已安装解压目录）。</summary>
    [RelayCommand]
    private async Task OpenInstallDirAsync()
    {
        var dir = Runtime?.InstallPath;
        if (string.IsNullOrEmpty(dir))
            dir = await ResolveExtractDirAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(dir))
        {
            StatusText = UiStrings.StatusNoInstalled;
            return;
        }
        TryOpenDirectory(dir);
    }

    /// <summary>卸载（停服 → 移除全部已安装登记；A16 状态机关联操作）。</summary>
    [RelayCommand]
    private async Task UninstallAsync()
    {
        if (Runtime is not null)
        {
            var stop = await _moduleRuntime.StopAsync(_flag).ConfigureAwait(true);
            if (!stop.Succeeded)
            {
                (StatusText, StatusDetail) = FailureText.Describe(UiStrings.StatusStopFailed, stop.Error);
                return;
            }
            Runtime = null;
        }
        var entries = await _store.ListAsync(_flag, CancellationToken.None).ConfigureAwait(true);
        var installed = entries.Where(x => x.State == PackageState.Installed).ToArray();
        foreach (var e in installed)
            await _store.RemoveAsync(e.Identity, CancellationToken.None).ConfigureAwait(true);
        InstalledVersions = new ObservableCollection<string>();
        SelectedVersion = null;
        StatusText = UiStrings.StatusUninstalled;
    }

    // ---- 内部实现 ----

    // 统一执行启停：忙碌禁用按钮 → 调协调器 → 结果文案 + 刷新运行态。
    private async Task RunAsync(
        Func<CancellationToken, Task<OperationResult>> op, string okText, string failText)
    {
        IsBusy = true;
        try
        {
            var result = await op(CancellationToken.None).ConfigureAwait(true);
            if (result.Succeeded)
            {
                StatusText = okText;
                StatusDetail = null; // 成功要清掉上次失败的正文
            }
            else
            {
                // 状态栏只放本地化前缀 + 错误码，中文诊断正文进详情（见 FailureText）。
                (StatusText, StatusDetail) = FailureText.Describe(failText, result.Error);
            }
        }
        catch (Exception ex)
        {
            (StatusText, StatusDetail) = FailureText.FromException(failText, ex);
        }
        finally
        {
            Runtime = _moduleRuntime.Runtime(_flag);
            IsBusy = false;
        }
    }

    // 解析配置编辑目标安装目录：优先运行态（运行中的版本），否则选中版本，否则最新已安装。
    private async Task<string?> ResolveExtractDirAsync()
    {
        if (Runtime?.InstallPath is { Length: > 0 } live)
            return live;
        await RefreshAsync().ConfigureAwait(true);
        var target = SelectedVersion ?? InstalledVersions.FirstOrDefault();
        if (target is null)
            return null;
        var entries = await _store.ListAsync(_flag, CancellationToken.None).ConfigureAwait(true);
        return entries.FirstOrDefault(x =>
            x.State == PackageState.Installed && x.Identity.Version == target)?.ExtractDir;
    }

    // 用系统文件管理器打开目录（跨平台经 UseShellExecute；失败仅状态提示不崩）。
    private void TryOpenDirectory(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusOpenFailed, ex.Message);
        }
    }
}
