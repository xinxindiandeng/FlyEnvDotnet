using System.IO;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui;

/// <summary>
/// 托盘图标控制器（P8 界面 07）：托盘图标生命周期 + 菜单装配 + 窗口显隐联动。
/// 最小化/关闭 → 隐藏窗口（常驻托盘）；托盘点击/菜单「显示主界面」→ 恢复前台。
/// 经 Avalonia TrayIcon 抽象（Win/Linux/mac 原生差异由框架消化），图标编译期内嵌（AOT 安全）。
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private readonly Window _window;
    private readonly ShellViewModel _shell;
    private readonly AppMenuModel _menuModel;
    private TrayIcon? _tray;

    /// <summary>构造托盘控制器。</summary>
    /// <param name="window">主窗口（显隐联动）。</param>
    /// <param name="shell">外壳视图模型（全部启停/退出命令）。</param>
    /// <param name="menuModel">应用菜单模型（关于/隐藏/退出；与系统菜单共享）。</param>
    public TrayIconController(Window window, ShellViewModel shell, AppMenuModel? menuModel = null)
    {
        _window = window;
        _shell = shell;
        _menuModel = menuModel ?? new AppMenuModel(window, shell);
    }

    /// <summary>初始化托盘图标（注册 TrayIcon + 菜单）。</summary>
    /// <param name="onAbout">关于菜单回调（导航到关于页）。</param>
    public void Initialize(Action? onAbout = null)
    {
        var menu = new NativeMenu();

        var show = new NativeMenuItem(UiStrings.TrayShow);
        show.Click += (_, _) => ShowWindow();
        var startAll = new NativeMenuItem(UiStrings.TrayStartAll);
        startAll.Click += async (_, _) => await _shell.StartAllCommand.ExecuteAsync(null);
        var stopAll = new NativeMenuItem(UiStrings.TrayStopAll);
        stopAll.Click += async (_, _) => await _shell.StopAllCommand.ExecuteAsync(null);
        var quit = new NativeMenuItem(UiStrings.TrayQuit);
        quit.Click += (_, _) => _shell.RequestExit?.Invoke();

        menu.Items.Add(show);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(startAll);
        menu.Items.Add(stopAll);
        menu.Items.Add(new NativeMenuItemSeparator());
        // 系统菜单三项（关于/隐藏/退出）复用（界面 12 共享命令模型）。
        foreach (var item in _menuModel.Build(onAbout ?? (() => { })))
            menu.Items.Add(item);

        _tray = new TrayIcon
        {
            Icon = LoadIcon(),
            ToolTipText = UiStrings.WindowTitle,
            Menu = menu,
        };
        _tray.Clicked += (_, _) => ShowWindow();
        _tray.IsVisible = true;
    }

    /// <summary>恢复/置顶主窗口（托盘点击 / 菜单「显示主界面」）。</summary>
    public void ShowWindow()
    {
        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>隐藏窗口到托盘（不退出）。</summary>
    public void HideWindow()
    {
        _window.Hide();
    }

    /// <summary>释放托盘资源。</summary>
    public void Dispose()
    {
        if (_tray is not null)
        {
            _tray.IsVisible = false;
            _tray = null;
        }
    }

    // 加载编译期内嵌图标（Assets/flyenv.ico → Bitmap → WindowIcon）。
    private static WindowIcon LoadIcon() => LoadWindowIcon();

    /// <summary>加载编译期内嵌窗口/托盘图标（MainWindow 标题栏与托盘同源）。</summary>
    internal static WindowIcon LoadWindowIcon()
    {
        using var stream = AssetLoader.Open(new Uri("avares://FlyEnv.Ui/Assets/flyenv.ico"));
        return new WindowIcon(new Bitmap(stream));
    }
}
