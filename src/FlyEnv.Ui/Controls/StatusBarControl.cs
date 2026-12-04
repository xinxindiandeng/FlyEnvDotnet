using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 状态栏（Shell 层 / 声明式）：健康点 · 模块摘要 · 版本 · 最近操作状态。
/// 数据上下文为 <see cref="ShellViewModel"/>；外观全部在 StatusBarControl.axaml，
/// 本类不再构建控件、不再持有主题订阅（颜色走 DynamicResource，主题切换自动跟随）。
/// </summary>
public partial class StatusBarControl : UserControl
{
    /// <summary>设计器预览用。</summary>
    public StatusBarControl() => InitializeComponent();

    /// <summary>构造状态栏。</summary>
    /// <param name="shell">外壳视图模型（摘要/版本/状态文案）。</param>
    public StatusBarControl(ShellViewModel shell) : this()
    {
        DataContext = shell;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
