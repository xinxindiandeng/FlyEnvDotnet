using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyEnv.Ui;

/// <summary>
/// 简单确认对话框（P8 非功能 §1 兜底：无第三方依赖，Avalonia 纯代码构建）。
/// 退出/危险操作二次确认用；返回是否确认。
/// </summary>
public static class MessageDialog
{
    /// <summary>显示模态确认框。</summary>
    /// <param name="owner">父窗口。</param>
    /// <param name="message">提示文案。</param>
    /// <param name="title">标题。</param>
    /// <param name="yesText">确认按钮文案（默认「确定」）。</param>
    /// <param name="noText">取消按钮文案（默认「取消」）。</param>
    /// <returns>true=用户确认。</returns>
    public static bool Confirm(Window owner, string message, string title,
        string? yesText = null, string? noText = null)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 420,
            Height = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false,
        };

        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(16, 16, 16, 8),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var yes = new Button { Content = yesText ?? UiStrings.BtnOk, Width = 88 };
        var no = new Button { Content = noText ?? UiStrings.BtnCancel, Width = 88 };
        var result = false;
        yes.Click += (_, _) => { result = true; dialog.Close(); };
        no.Click += (_, _) => dialog.Close();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 0, 16, 14),
        };
        buttons.Children.Add(no);
        buttons.Children.Add(yes);

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(text);
        dialog.Content = root;
        dialog.ShowDialog(owner);
        return result;
    }
}
