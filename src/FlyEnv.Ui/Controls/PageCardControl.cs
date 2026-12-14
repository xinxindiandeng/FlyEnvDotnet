using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 页面内容卡片：14px 圆角、Surface 底、1px 描边、外边距 12。
/// Padding=0（由各 View 自带 Margin 提供内边距，避免双重）。
/// 在 ModuleView/ShellNavigator 渲染时包裹页面，统一视觉层次。主题切换刷新底色与描边。
/// </summary>
public sealed class PageCardControl : Border, IDisposable
{
    private readonly UiThemeScope _theme;

    public PageCardControl()
    {
        CornerRadius = new CornerRadius(14);
        Background = UiTheme.Surface;
        BorderBrush = UiTheme.Border;
        BorderThickness = new Thickness(1);
        Padding = new Thickness(0);
        Margin = new Thickness(12, 0, 12, 12);
        _theme = new UiThemeScope(() =>
        {
            Background = UiTheme.Surface;
            BorderBrush = UiTheme.Border;
        });
    }

    public void Dispose() => _theme.Dispose();
}
