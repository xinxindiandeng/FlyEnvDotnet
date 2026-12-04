using Avalonia.Controls;
using FlyEnv.Ui.Controls;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Shell;

/// <summary>状态栏区域（Shell 层）：包装 StatusBarControl（模块/运行中摘要）。</summary>
public sealed class StatusBarRegion : UserControl
{
    public StatusBarRegion(ShellViewModel shell)
    {
        Content = new StatusBarControl(shell);
    }
}
