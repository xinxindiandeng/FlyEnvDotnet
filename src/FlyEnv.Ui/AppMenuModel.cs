using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui;

/// <summary>
/// 应用菜单模型（P8 界面 12 系统菜单 + 界面 07 托盘菜单共享）。
/// 三项核心：关于 / 隐藏到托盘 / 退出（退出顺序：停服 → 释放 → 退出）。
/// 命令经 <see cref="ShellViewModel"/> 绑定（禁反射）；跨平台差异由 Avalonia NativeMenu 消化。
/// </summary>
public sealed class AppMenuModel
{
    private readonly Window _window;
    private readonly ShellViewModel _shell;

    /// <summary>构造应用菜单模型。</summary>
    /// <param name="window">主窗口（显隐联动）。</param>
    /// <param name="shell">外壳视图模型（退出/关于命令）。</param>
    public AppMenuModel(Window window, ShellViewModel shell)
    {
        _window = window;
        _shell = shell;
    }

    /// <summary>关于菜单项。</summary>
    public NativeMenuItem AboutItem => new(UiStrings.MenuAbout);

    /// <summary>隐藏到托盘菜单项。</summary>
    public NativeMenuItem HideItem => new(UiStrings.MenuHide);

    /// <summary>退出菜单项（转发 RequestExit：二次确认 + 停服 + 释放）。</summary>
    public NativeMenuItem QuitItem => new(UiStrings.MenuQuit);

    /// <summary>装配三项菜单（订阅点击：关于 → 导航回调；隐藏 → Hide；退出 → RequestExit）。</summary>
    /// <param name="onAbout">关于回调（组合根装配：导航到关于页）。</param>
    /// <returns>组装完成的菜单项列表。</returns>
    public IReadOnlyList<NativeMenuItem> Build(Action onAbout)
    {
        var about = AboutItem;
        about.Click += (_, _) => onAbout();
        var hide = HideItem;
        hide.Click += (_, _) => _window.Hide();
        var quit = QuitItem;
        quit.Click += (_, _) => _shell.RequestExit?.Invoke();
        return new[] { about, hide, quit };
    }
}
