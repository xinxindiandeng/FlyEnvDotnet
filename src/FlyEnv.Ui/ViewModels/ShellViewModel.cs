using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 外壳视图模型（P8 界面 01 顶栏工具条 / 07 托盘 / 12 系统菜单 / 00 状态栏共享）。
/// 一键启停（对 <see cref="IModuleRegistry.LifecycleFlags"/> 原子生效、防重入、失败聚结不中断）、
/// 状态栏摘要（模块数 + 运行中 + 整体健康）、退出/日志/关于请求经回调由窗口层装配。
/// 无 Avalonia 依赖 → 可在无显示环境单测。
/// </summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly ModuleRuntimeStore _runtime;
    private readonly IReadOnlyList<ModuleFlag> _lifecycleFlags;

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
    public ShellViewModel(IModuleRegistry registry, ModuleRuntimeStore runtime, int totalModules)
    {
        _runtime = runtime;
        _lifecycleFlags = registry.LifecycleFlags();
        TotalModules = totalModules;
        Version = AppVersionInfo.Current;
        RunningCount = runtime.RunningServices().Count;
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
