using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Events;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 外壳视图模型（P8 界面 01 顶栏工具条 / 07 托盘 / 12 系统菜单 / 00 状态栏共享）。
/// 一键启停（对 <see cref="IModuleRegistry.LifecycleFlags"/> 原子生效、防重入、失败聚结不中断）、
/// 状态栏摘要（模块数 + 运行中 + 整体健康）、通知横幅（订阅 <see cref="UserNotified"/>）、
/// 退出/日志/关于请求经回调由窗口层装配。
/// 无 Avalonia 依赖（调度器经委托注入）→ 可在无显示环境单测。
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private readonly ModuleRuntimeStore _runtime;
    private readonly IReadOnlyList<ModuleFlag> _lifecycleFlags;
    private IDisposable? _notificationSubscription;

    /// <summary>是否忙碌（一键启停闸门）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>最近操作结果文本（顶栏状态提示）。</summary>
    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>状态栏：模块总数。</summary>
    [ObservableProperty]
    private int _totalModules;

    /// <summary>状态栏：运行中模块数。</summary>
    [ObservableProperty]
    private int _runningCount;

    /// <summary>是否有待展示的通知（横幅显隐的唯一事实源）。</summary>
    [ObservableProperty]
    private bool _hasNotification;

    /// <summary>通知标题（短句，如「安装完成」）。</summary>
    [ObservableProperty]
    private string _notificationTitle = string.Empty;

    /// <summary>通知正文（模块/版本/失败原因等上下文）。</summary>
    [ObservableProperty]
    private string _notificationMessage = string.Empty;

    /// <summary>通知级别（决定横幅强调色）。</summary>
    [ObservableProperty]
    private NotificationLevel _notificationLevel = NotificationLevel.Info;

    /// <summary>横幅强调色：信息。</summary>
    public bool NotificationIsInfo => NotificationLevel == NotificationLevel.Info;

    /// <summary>横幅强调色：成功。</summary>
    public bool NotificationIsSuccess => NotificationLevel == NotificationLevel.Success;

    /// <summary>横幅强调色：警告。</summary>
    public bool NotificationIsWarning => NotificationLevel == NotificationLevel.Warning;

    /// <summary>横幅强调色：错误。</summary>
    public bool NotificationIsError => NotificationLevel == NotificationLevel.Error;

    /// <summary>状态栏摘要文本（"{0} 模块 · {1} 运行中"；随 RunningCount 刷新）。</summary>
    public string ModuleSummary
        => string.Format(CultureInfo.CurrentCulture, UiStrings.StatusModuleSummary, TotalModules, RunningCount);

    /// <summary>一键启停按钮的图标字形（运行中 → 停止方块；空闲 → 播放三角）。用几何字符而非 emoji，跨字体渲染稳定。</summary>
    public string GroupDoGlyph => RunningCount > 0 ? "■" : "▶";

    /// <summary>是否已有服务在跑（决定一键启停的语义与图标色）。</summary>
    public bool IsRunning => RunningCount > 0;

    /// <summary>状态栏：应用版本。</summary>
    public string Version { get; }

    /// <summary>状态栏版本文案（"v1.0.0"；格式化在 VM 内完成，视图不写 string.Format）。</summary>
    public string VersionText => string.Format(CultureInfo.CurrentCulture, UiStrings.StatusVersion, Version);

    /// <summary>退出请求回调（窗口层注入：二次确认 → 全部停止 → 释放 → 退出）。</summary>
    public Action? RequestExit { get; set; }

    /// <summary>应用日志请求回调（窗口层注入：切到全局日志中心）。</summary>
    public Action? RequestAppLog { get; set; }

    /// <summary>关于请求回调（窗口层注入：切到关于页）。</summary>
    public Action? RequestAbout { get; set; }

    /// <summary>折叠请求回调（窗口层注入：切换侧边栏宽度）。</summary>
    public Action? RequestToggleSidebar { get; set; }

    /// <summary>构造外壳视图模型。</summary>
    /// <param name="registry">模块注册表（生命周期模块列表）。</param>
    /// <param name="runtime">模块运行态门面（组合根统一注入；一键启停/运行计数）。</param>
    /// <param name="totalModules">模块总数（状态栏摘要）。</param>
    /// <param name="events">事件总线（null=不订阅通知，测试可用假总线驱动）。</param>
    /// <param name="uiPost">UI 线程调度器（生产传 <c>Dispatcher.UIThread.Post</c>；null=同步执行，供无 UI 测试）。</param>
    public ShellViewModel(IModuleRegistry registry, ModuleRuntimeStore runtime, int totalModules,
        IEventBus? events = null, Action<Action>? uiPost = null)
    {
        _runtime = runtime;
        _lifecycleFlags = registry.LifecycleFlags();
        TotalModules = totalModules;
        Version = AppVersionInfo.Current;
        RunningCount = runtime.RunningServices().Count;

        // 通知事件在后台线程到达：必须 Post 回 UI 线程再改 ObservableProperty。
        // 用委托注入而不是直接引用 Dispatcher，保持本类无 Avalonia 依赖（与 CronViewModel 同一取舍）。
        _notificationSubscription = events?.Subscribe<UserNotified>((e, _) =>
        {
            void Apply() => ShowNotification(e.Level, e.Title, e.Message);
            if (uiPost is null)
                Apply();
            else
                uiPost(Apply);
            return Task.CompletedTask;
        });
    }

    /// <summary>展示一条通知（新通知覆盖上一条；用户点关闭或自动超时后收起）。</summary>
    public void ShowNotification(NotificationLevel level, string title, string message)
    {
        NotificationLevel = level;
        NotificationTitle = title;
        NotificationMessage = message;
        HasNotification = true;
    }

    /// <summary>收起通知横幅。</summary>
    public void DismissNotification() => HasNotification = false;

    /// <summary>关闭按钮（横幅右上角）。</summary>
    [RelayCommand]
    private void Dismiss() => DismissNotification();

    /// <summary>取消事件订阅（窗口释放/测试收尾；可重复调用）。</summary>
    public void Dispose()
    {
        _notificationSubscription?.Dispose();
        _notificationSubscription = null;
    }

    /// <summary>全部启动（对生命周期模块逐个启动；任一失败仅聚结提示，不中断）。</summary>
    [RelayCommand]
    private async Task StartAllAsync()
    {
        await RunAllAsync(start: true).ConfigureAwait(true);
    }

    /// <summary>全部停止（对运行中模块逐个停止；任一失败仅聚结提示，不中断）。</summary>
    [RelayCommand]
    private async Task StopAllAsync()
    {
        await RunAllAsync(start: false).ConfigureAwait(true);
    }

    /// <summary>
    /// 一键启停（顶栏单一按钮）：有服务在跑 → 全部停止；否则 → 全部启动。
    /// 语义由 <see cref="RunningCount"/> 决定，不引入第三态；忙碌时由 <see cref="IsBusy"/> 闸门拦住。
    /// </summary>
    [RelayCommand]
    private Task ToggleGroupAsync() => RunningCount > 0 ? StopAllAsync() : StartAllAsync();

    /// <summary>顶栏退出按钮（二次确认由窗口层弹窗；此处仅转发）。</summary>
    [RelayCommand]
    private void Exit() => RequestExit?.Invoke();

    /// <summary>打开应用日志中心。</summary>
    [RelayCommand]
    private void OpenAppLog() => RequestAppLog?.Invoke();

    /// <summary>关于页。</summary>
    [RelayCommand]
    private void About() => RequestAbout?.Invoke();

    /// <summary>折叠/展开侧边栏。</summary>
    [RelayCommand]
    private void ToggleSidebar() => RequestToggleSidebar?.Invoke();

    /// <summary>刷新状态栏摘要（运行中计数；由窗口定时/事件驱动）。</summary>
    public void RefreshSummary()
    {
        RunningCount = _runtime.RunningServices().Count;
    }

    // 运行计数是三个展示属性的事实源：改一处就够，派生文案/图标/布尔都要跟着通知，
    // 否则界面会出现"数字变了、按钮还是播放三角"的不一致。
    partial void OnRunningCountChanged(int value)
    {
        OnPropertyChanged(nameof(ModuleSummary));
        OnPropertyChanged(nameof(GroupDoGlyph));
        OnPropertyChanged(nameof(IsRunning));
    }

    // 强调色四选一：用互斥布尔驱动四条 DynamicResource 色条，避免转换器返回静态色在切主题后过期
    //（与状态栏健康点同一做法）。
    partial void OnNotificationLevelChanged(NotificationLevel value)
    {
        OnPropertyChanged(nameof(NotificationIsInfo));
        OnPropertyChanged(nameof(NotificationIsSuccess));
        OnPropertyChanged(nameof(NotificationIsWarning));
        OnPropertyChanged(nameof(NotificationIsError));
    }

    // 一键启停：版本解析与逐模块启停统一走 ModuleRuntimeStore；本层只管忙碌闸门/文案/摘要。
    private async Task RunAllAsync(bool start)
    {
        if (IsBusy)
            return; // 防重入
        IsBusy = true;
        StatusText = UiStrings.StatusReady;
        try
        {
            var failures = await _runtime.RunAllAsync(_lifecycleFlags, start).ConfigureAwait(true);

            StatusText = failures == 0
                ? start ? UiStrings.ModuleAllStarted : UiStrings.ModuleAllStopped
                : string.Format(CultureInfo.CurrentCulture, UiStrings.ModuleOpsFailed, failures);
        }
        finally
        {
            RefreshSummary();
            IsBusy = false;
        }
    }
}

/// <summary>应用版本（P8 关于页/状态栏；程序集编译期读取，AOT 安全）。</summary>
internal static class AppVersionInfo
{
    /// <summary>当前应用版本（程序集版本，缺省 1.0.0）。</summary>
    public static string Current
        => typeof(AppVersionInfo).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
}
