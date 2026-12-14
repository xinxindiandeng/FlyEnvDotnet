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
/// 模块项（P8 界面 01 侧边栏数据模型）。
/// 由 <see cref="ModuleDescriptor"/> 驱动：图标/名称经 UI 元数据解析（禁硬编码分支），
/// 运行态经 <see cref="IRuntimeStateLookup"/> 查询、已安装经 <see cref="IPackageStore"/> 判定。
/// 启停命令（Start/Stop）绑定 <see cref="ILifecycleCoordinator"/>（A3 仲裁入口）。
/// 无 Avalonia 依赖 → 可在无显示环境单测。
/// </summary>
public sealed partial class ModuleItem : ObservableObject
{
    private readonly ModuleRuntimeStore _moduleRuntime;
    private readonly ModuleFlag _flag;

    /// <summary>模块描述符（元数据单一来源）。</summary>
    public ModuleDescriptor Descriptor { get; }

    /// <summary>模块标识。</summary>
    public ModuleFlag Flag => Descriptor.Flag;

    /// <summary>显示名（descriptor.DisplayName 优先）。</summary>
    public string DisplayName { get; }

    /// <summary>图标标记（显示名派生的 1–2 字符；侧边栏/总览底块里显示）。</summary>
    public string Monogram { get; }

    /// <summary>是否具备启停生命周期（侧边栏开关显隐）。</summary>
    public bool IsService => Descriptor.IsService;

    /// <summary>运行态登记（null=未运行）。</summary>
    [ObservableProperty]
    private ServiceRuntimeEntry? _runtime;

    /// <summary>是否有运行态登记（供列表行"运行中显示停止"的显隐判据）。</summary>
    public bool IsRunning => Runtime is not null;

    /// <summary>是否显示启动按钮（已安装且当前未运行；运行中只显示停止）。</summary>
    public bool ShowStart => IsInstalled && Runtime is null;

    /// <summary>是否已安装（存在 Installed 版本；false=开关禁用）。</summary>
    [ObservableProperty]
    private bool _isInstalled;

    /// <summary>是否忙碌（启停防重入）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>是否当前选中（侧边栏高亮；由 <see cref="MainViewModel.SelectModule"/> 统一维护）。</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>是否在侧栏显示（对应 demo ModuleShowHide：设置页开关驱动，控件侧订阅同步）。</summary>
    [ObservableProperty]
    private bool _isSidebarVisible = true;

    /// <summary>开关可用性（已安装且不忙；供侧边栏开关 IsEnabled 绑定）。</summary>
    public bool CanToggle => IsInstalled && !IsBusy;

    /// <summary>操作状态文本（启停结果）。</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>
    /// 失败详情（完整诊断正文）：**不进状态栏**，只作悬停提示。
    /// 为什么分开：应用层 49 条长诊断仍是中文（见审计 N-2），直接塞进状态栏会让
    /// 非中文用户看到"界面母语、报错中文"。策略是「状态栏=本地化通用语+错误码，
    /// 详情走悬停与日志」，这样既保住排障信息，又不在界面上混语言。
    /// 没有正文时为 null（空字符串会弹出空白提示框）。
    /// </summary>
    [ObservableProperty]
    private string? _statusDetail;

    /// <summary>构造模块项。</summary>
    /// <param name="descriptor">模块描述符。</param>
    /// <param name="runtime">模块运行态门面（组合根统一注入的唯一实例）。</param>
    public ModuleItem(ModuleDescriptor descriptor, ModuleRuntimeStore runtime)
    {
        Descriptor = descriptor;
        _flag = descriptor.Flag;
        _moduleRuntime = runtime;
        DisplayName = ModuleUiMeta.DisplayName(descriptor);
        Monogram = ModuleUiMeta.Monogram(descriptor);
        Runtime = _moduleRuntime.Runtime(_flag);
        PropertyChanged += OnPropertyChanged;
    }

    private void OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsInstalled) or nameof(IsBusy))
            OnPropertyChanged(nameof(CanToggle));
        if (e.PropertyName == nameof(Runtime))
            OnPropertyChanged(nameof(IsRunning));
        if (e.PropertyName is nameof(IsInstalled) or nameof(Runtime))
            OnPropertyChanged(nameof(ShowStart));
    }

    /// <summary>服务状态变更回调（View 层订阅 EventBus 后 marshal 到 UI 线程调用）。</summary>
    public void OnStatusChanged(ServiceStatusChanged e)
    {
        if (e.Flag != _flag)
            return;
        Runtime = e.State == ServiceRunState.Stopped ? null : _moduleRuntime.Runtime(_flag);
    }

    /// <summary>刷新已安装/运行态（侧边栏进入时调用；无服务生命周期模块直接跳过）。</summary>
    [RelayCommand]
    private async Task RefreshStateAsync()
    {
        if (!IsService)
            return;
        IsBusy = true;
        try
        {
            var versions = await _moduleRuntime.InstalledVersionsAsync(_flag).ConfigureAwait(true);
            IsInstalled = versions.Count > 0;
            Runtime = _moduleRuntime.Runtime(_flag);
        }
        finally { IsBusy = false; }
    }

    /// <summary>启动服务（经 A3 仲裁；目标版本=最新已安装版本）。</summary>
    [RelayCommand]
    private async Task StartAsync()
    {
        var version = await _moduleRuntime.LatestInstalledVersionAsync(_flag).ConfigureAwait(true);
        if (version is null)
        {
            StatusText = UiStrings.ModuleNotInstalled;
            return;
        }
        await RunAsync(ct => _moduleRuntime.StartAsync(_flag, version, ct),
            UiStrings.ModuleRunning, UiStrings.ModuleStartFailed).ConfigureAwait(true);
    }

    /// <summary>停止服务（经 A3 仲裁；整树终止）。</summary>
    [RelayCommand]
    private async Task StopAsync()
    {
        await RunAsync(ct => _moduleRuntime.StopAsync(_flag, ct),
            UiStrings.ModuleStopped, UiStrings.ModuleStopFailed).ConfigureAwait(true);
    }

    // 统一执行启停：忙碌闸门 → 调协调器 → 状态文案 + 刷新运行态。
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
                StatusDetail = null; // 成功要清掉上次失败的正文，否则悬停还挂着旧报错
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
}
