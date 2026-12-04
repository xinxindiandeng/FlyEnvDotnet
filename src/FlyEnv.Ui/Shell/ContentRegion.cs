using Avalonia;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Animation;

namespace FlyEnv.Ui.Shell;

/// <summary>
/// 内容区域容器（Shell 层）：挂载导航激活的页面组件。
/// 带页面切换淡入过渡；不感知任何页面类型。
/// </summary>
public sealed class ContentRegion : ContentControl
{
    public ContentRegion()
    {
        Margin = new Thickness(0);
        ClipToBounds = true;
        // 页面切换淡入（非功能设计 §6 优雅：切换有过渡）。
        Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160) },
        };
        // 切换后触发淡入：内容变化时先置透明再恢复。
        PropertyChanged += OnContentChanged;
    }

    private void OnContentChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ContentProperty)
        {
            Opacity = 0;
            Dispatcher.UIThread.Post(() => Opacity = 1, DispatcherPriority.Background);
        }
    }
}
