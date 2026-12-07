using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Markup.Xaml.MarkupExtensions;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.Shell;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui;

/// <summary>
/// 主窗口（容器化重构）：持有 <see cref="MainShell"/> 四区域 + <see cref="NavigationService"/>。
/// 窗口只做外壳职责：无边框/托盘/状态栏定时/关闭拦截/默认导航；页面切换全部经导航服务。
/// 关闭语义按设置（closeToTray）：缩到托盘，或停服后退出（退出走宿主显式 Shutdown）。
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    private readonly MainShell _shell;
    private readonly MainViewModel _vm;
    private readonly NavigationService _nav;
    private readonly ShellViewModel _shellVm;
    private readonly TrayIconController? _tray;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _notificationTimer;
    private readonly bool _closeToTray;
    private readonly Action? _requestShutdown;
    private bool _closingConfirmed;
    private bool _shutdownStarted;

    /// <summary>构造主窗口。</summary>
    /// <param name="vm">主视图模型（分组模块列表；侧边栏数据源）。</param>
    /// <param name="shell">外壳视图模型（一键启停/状态栏/托盘命令）。</param>
    /// <param name="registry">页面注册表（侧边栏菜单 + 导航解析；组合根装配）。</param>
    /// <param name="closeToTray">关闭窗口时缩小到托盘（false=关闭即停服退出）。</param>
    /// <param name="requestShutdown">显式结束桌面生命周期的回调（宿主提供；null=仅关闭窗口）。</param>
    public MainWindow(MainViewModel vm, ShellViewModel shell, IPageRegistry registry,
        bool closeToTray = true, Action? requestShutdown = null)
    {
        _vm = vm;
        _shellVm = shell;
        _closeToTray = closeToTray;
        _requestShutdown = requestShutdown;
        Title = UiStrings.WindowTitle;
        Width = 1120;
        Height = 720;
        MinWidth = 760;
        MinHeight = 520;
        // 无边框 + 自定义标题栏（对齐 demo TitleBar）。
        // Avalonia 12 把 SystemDecorations/ChromeHints 合并为 WindowDecorations；
        // 拖动仍由 TitleBarControl.BeginMoveDrag 负责。
        WindowDecorations = WindowDecorations.None;
        Icon = TrayIconController.LoadWindowIcon();
        this.Bind(Window.BackgroundProperty, new DynamicResourceExtension("Brush.WindowBackground"));

        // 导航服务（先建，MainShell 侧边栏使用）→ MainShell 四区域 → 绑定内容容器。
        _nav = new NavigationService(registry);
        _shell = new MainShell(registry, _nav, shell, vm, this);
        _nav.Attach(_shell.ContentRegion);
        Content = _shell;

        // 状态栏定时刷新（2s；运行中计数随服务状态变化）。
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusTimer.Tick += (_, _) => shell.RefreshSummary();
        _statusTimer.Start();

        // 通知横幅自动收起：新通知到达时重置计时；用户点 × 后计时无副作用（Dismiss 幂等）。
        _notificationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _notificationTimer.Tick += (_, _) =>
        {
            _notificationTimer.Stop();
            shell.DismissNotification();
        };
        shell.PropertyChanged += OnShellPropertyChanged;

        // 托盘（关闭即托盘常驻；退出走托盘/系统菜单；关于经托盘菜单）。
        _tray = new TrayIconController(this, shell);
        try
        {
            _tray.Initialize(() => _nav.Navigate("global:about"));
        }
        catch (Exception)
        {
            // 托盘初始化失败（无托盘环境）不阻塞主窗口。
        }
        Closing += OnClosing;

        // 默认导航：启动组页（对齐 demo /startup-group 默认页）；未注册回退第一模块。
        if (registry.Find("global:startup-group") is not null)
            _nav.Navigate("global:startup-group");
        else if (vm.SelectedModule is { } first)
            _nav.Navigate("module:" + first.Flag.Name);

        // 外壳命令回调装配（退出/应用日志/关于/折叠 → 导航服务）。
        shell.RequestExit = RequestExit;
        shell.RequestAppLog = () => _nav.Navigate("global:log-center");
        shell.RequestAbout = () => _nav.Navigate("global:about");
        shell.RequestToggleSidebar = _shell.ToggleSidebar;
    }

    /// <summary>
    /// 导航到指定页面 Id（同侧边栏点击）。供宿主外部入口（托盘/深链）与截图工具复用，
    /// 避免为"切到某页"再造一条与侧边栏不同的路径。
    /// </summary>
    /// <param name="pageId">页面 Id（如 <c>module:nginx</c> / <c>global:settings</c>）。</param>
    public void Navigate(string pageId) => _nav.Navigate(pageId);

    /// <summary>关闭拦截：缩到托盘（默认）或停服后退出（closeToTray=false）。</summary>
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closingConfirmed)
            return; // 退出路径（托盘/系统菜单/窗口关闭已确认）放行。

        // 系统注销/关机、或应用级关停：不要拦（否则托盘常驻会拖住 Windows 注销）。
        // 停服由宿主关停链路（ShutdownAsync/DrainAsync）兜底，此处只放行窗口关闭。
        if (e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
            return;

        // 先取消：两种语义都不能让窗口立即消失——托盘要保留窗口，退出要等停服完成。
        e.Cancel = true;
        if (_shutdownStarted)
            return; // 已在退出流程中（重复点击关闭不重复停服）。
        if (_closeToTray)
        {
            _tray?.HideWindow();
            return;
        }
        _ = ShutdownAsync(); // 关闭即退出：停服 → 真正 Close → 宿主显式 Shutdown。
    }

    /// <summary>退出流程：二次确认 → 全部停止 → 释放 → 退出（优雅关闭顺序）。</summary>
    private void RequestExit()
    {
        if (!MessageDialog.Confirm(this, UiStrings.ConfirmExit, UiStrings.ConfirmTitle,
                UiStrings.ToolbarExit, UiStrings.BtnCancel))
            return;
        _closingConfirmed = true;
        _ = ShutdownAsync();
    }

    // 异步关停：停止全部服务 → 关闭窗口 → 显式结束生命周期（Program 收尾）。
    private async Task ShutdownAsync()
    {
        if (_shutdownStarted)
            return;
        _shutdownStarted = true;
        try
        {
            await _shellVm.StopAllCommand.ExecuteAsync(null);
        }
        catch (Exception)
        {
            // 停止失败不阻塞退出。
        }
        _statusTimer.Stop();
        _closingConfirmed = true;
        try
        {
            Close();
        }
        finally
        {
            // 生命周期以 OnExplicitShutdown 收口：窗口关闭不再隐式退出进程，
            // 必须显式 Shutdown（AutoHide 下窗口可能从未显示过；Close 失败也不能留下无窗口进程）。
            _requestShutdown?.Invoke();
        }
    }

    /// <summary>释放资源（窗口关闭时调用，防泄漏）。</summary>
    // 新通知到达 → 重置自动收起计时（关闭按钮路径由 VM 直接改 HasNotification，不会重启计时）。
    private void OnShellPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ShellViewModel.HasNotification) || !_shellVm.HasNotification)
            return;
        _notificationTimer.Stop();
        _notificationTimer.Start();
    }

    public void Dispose()
    {
        _statusTimer.Stop();
        _notificationTimer.Stop();
        _shellVm.PropertyChanged -= OnShellPropertyChanged;
        _shellVm.Dispose();
        _shell.Dispose();
        _tray?.Dispose();
        _nav.Dispose();
        _vm.Dispose();
    }
}
