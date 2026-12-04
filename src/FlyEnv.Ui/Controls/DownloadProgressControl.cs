using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;

namespace FlyEnv.Ui.Controls;

/// <summary>下载进度条组件（X4 复用控件）。进度百分比经依赖属性暴露，供视图绑定。</summary>
public sealed class DownloadProgressControl : UserControl
{
    /// <summary>进度百分比（0-100）依赖属性。</summary>
    public static readonly StyledProperty<int> PercentProperty =
        AvaloniaProperty.Register<DownloadProgressControl, int>(nameof(Percent));

    /// <summary>进度百分比。</summary>
    public int Percent
    {
        get => GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    /// <summary>构造进度条控件（内部 ProgressBar 绑定到本控件的 Percent）。</summary>
    public DownloadProgressControl()
    {
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 18 };
        // 决策：内部条绑定到自身 Percent 属性（控件封装，外部只设 Percent）。
        bar.Bind(ProgressBar.ValueProperty, new Binding { Source = this, Path = nameof(Percent) });
        Content = bar;
    }
}
