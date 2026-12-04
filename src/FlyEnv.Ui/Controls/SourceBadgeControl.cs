using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace FlyEnv.Ui.Controls;

/// <summary>来源标识徽章组件（X4 复用控件）。显示下载源 SourceId（如 builtin.one-env）。</summary>
/// <remarks>
/// 底/字成对取资源画刷（FLY1501 + FLY1502）：既保证主题切换自动刷新，
/// 也保证深色下不是「亮蓝底 + 白字」（2.7:1）而是「暗蓝底 + 提亮蓝字」（5.7:1）。
/// </remarks>
public sealed class SourceBadgeControl : UserControl
{
    /// <summary>来源标识依赖属性。</summary>
    public static readonly StyledProperty<string> SourceIdProperty =
        AvaloniaProperty.Register<SourceBadgeControl, string>(nameof(SourceId));

    /// <summary>来源标识。</summary>
    public string SourceId
    {
        get => GetValue(SourceIdProperty);
        set => SetValue(SourceIdProperty, value);
    }

    private readonly TextBlock _text;

    /// <summary>构造徽章（圆角底 + 对比足够的文字；两态色由资源成对给出）。</summary>
    public SourceBadgeControl()
    {
        _text = new TextBlock { Margin = new Thickness(6, 2, 6, 2), FontSize = 11 };
        _text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.BadgeInfoText"));
        // 决策：文本绑定到自身 SourceId（控件封装）。
        _text.Bind(TextBlock.TextProperty, new Binding { Source = this, Path = nameof(SourceId) });
        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            Child = _text,
        };
        border.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Brush.BadgeInfoBackground"));
        Content = border;
    }
}
