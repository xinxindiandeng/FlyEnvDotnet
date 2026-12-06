using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using TKCode.Arc;

namespace FlyEnv.Ui;

/// <summary>
/// 主题管理器（P8 界面 08 §3）：浅色/深色/跟随系统切换。
/// 经 <see cref="Application.RequestedThemeVariant"/> 生效（UI 线程调用，不重建窗口）；
/// 联动 <see cref="UiTheme"/> 语义色板（深浅二态；System 模式按主窗口实际变体判定）。
/// 纯数据 + 框架 API，无反射（AOT 安全）。
/// </summary>
public enum ThemeMode
{
    Light,
    Dark,
    System,
}

public static class ThemeManager
{
    /// <summary>应用主题（RequestedThemeVariant 切换 + 语义色板联动）。</summary>
    /// <param name="mode">主题模式。</param>
    public static void Apply(ThemeMode mode)
    {
        var app = Avalonia.Application.Current;
        if (app is null)
            return;
        var variant = mode switch
        {
            ThemeMode.Light => ThemeVariant.Light,
            ThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
        app.RequestedThemeVariant = variant;

        // 语义色板联动：深浅二态；System 模式按主窗口实际变体判定（窗口存在时可用）。
        var dark = mode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => (app.ApplicationLifetime as ClassicDesktopStyleApplicationLifetime)
                ?.MainWindow?.ActualThemeVariant == ThemeVariant.Dark,
        };
        UiTheme.SetDark(dark);

        // Arc 控件（配置/日志 CodeEditor）走自己的令牌主题，不读 RequestedThemeVariant。
        // 不联动的话，深色应用里编辑器仍是浅色底（截图门禁在深色页一眼可见）。
        ArcTheme.Apply(t => t.Appearance(
            mode == ThemeMode.System ? ArcAppearance.System : dark ? ArcAppearance.Dark : ArcAppearance.Light));
    }
}
