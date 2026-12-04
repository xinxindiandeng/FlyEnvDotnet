using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 空态/加载态/降级占位控件（P8 非功能 §6 优雅：不白屏、不报错弹窗刷屏）。
/// 居中图标 + 主文案 + 可选说明；经 <see cref="UiTheme"/> 色板适配深浅色。
/// 用于：导航降级占位（视图构造失败）、列表空态（版本/日志/审计）。
/// </summary>
public sealed class PlaceholderControl : UserControl
{
    /// <summary>主文案依赖属性。</summary>
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<PlaceholderControl, string>(nameof(Text));

    /// <summary>说明文案依赖属性（可选）。</summary>
    public static readonly StyledProperty<string?> HintProperty =
        AvaloniaProperty.Register<PlaceholderControl, string?>(nameof(Hint));

    /// <summary>图标字符依赖属性（默认 📭；可换 ⏳/⚠️）。</summary>
    public static readonly StyledProperty<string> GlyphProperty =
        AvaloniaProperty.Register<PlaceholderControl, string>(nameof(Glyph), "📭");

    /// <summary>主文案。</summary>
    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>说明文案（null=不显示）。</summary>
    public string? Hint
    {
        get => GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    /// <summary>图标字符。</summary>
    public string Glyph
    {
        get => GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>构造占位控件（图标 + 主文案 + 说明）。</summary>
    public PlaceholderControl()
    {
        var glyph = new TextBlock { FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
        glyph.Bind(TextBlock.TextProperty, new Binding(nameof(Glyph)) { Source = this });

        // 语义色走 DynamicResource（不订阅 UiTheme.Changed）：
        // 占位控件是短生命周期内容，订阅静态事件反而要求调用方实现 Dispose 才不漏。
        // App.Resources 的 Brush.* 在主题切换时由 ApplyThemeResources 统一刷新。
        var title = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        title.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.TextPrimary"));
        title.Bind(TextBlock.TextProperty, new Binding(nameof(Text)) { Source = this });

        var hint = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        hint.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.TextSecondary"));
        hint.Bind(TextBlock.TextProperty, new Binding(nameof(Hint)) { Source = this });
        hint.Bind(Visual.IsVisibleProperty, new Binding(nameof(Hint))
        {
            Source = this,
            Converter = new FuncValueConverter<string?, bool>(h => !string.IsNullOrEmpty(h)),
        });

        var stack = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        stack.Children.Add(glyph);
        stack.Children.Add(title);
        stack.Children.Add(hint);

        Content = stack;
    }
}
