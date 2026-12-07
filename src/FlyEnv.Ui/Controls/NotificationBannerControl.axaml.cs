using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 通知横幅（Shell 层）：绑定 <see cref="ShellViewModel"/> 的通知四元组（显隐/级别/标题/正文）。
/// 外观在 NotificationBannerControl.axaml；本类只做数据上下文注入。
/// </summary>
public partial class NotificationBannerControl : UserControl
{
    /// <summary>设计器预览用。</summary>
    public NotificationBannerControl() => InitializeComponent();

    /// <summary>构造横幅并绑定外壳 VM。</summary>
    /// <param name="shell">外壳视图模型（通知状态与关闭命令）。</param>
    public NotificationBannerControl(ShellViewModel shell) : this()
    {
        DataContext = shell;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
