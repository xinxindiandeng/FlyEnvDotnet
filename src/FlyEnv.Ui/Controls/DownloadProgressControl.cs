using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 下载进度条组件（X4 复用控件）：进度条 + 百分比/字节文案。
/// <para>
/// 只画一根条是不够的——用户要判断"还要等多久"，需要的正是百分比与已收/总量；
/// 大包（mysql/ollama 动辄几百 MB）没有数字时，条走到一半和卡死看起来一模一样。
/// </para>
/// </summary>
public sealed class DownloadProgressControl : UserControl
{
    /// <summary>进度百分比（0-100）依赖属性。</summary>
    public static readonly StyledProperty<int> PercentProperty =
        AvaloniaProperty.Register<DownloadProgressControl, int>(nameof(Percent));

    /// <summary>已接收字节数。</summary>
    public static readonly StyledProperty<long> ReceivedBytesProperty =
        AvaloniaProperty.Register<DownloadProgressControl, long>(nameof(ReceivedBytes));

    /// <summary>总字节数（&lt;=0 表示未知：服务器没给 Content-Length）。</summary>
    public static readonly StyledProperty<long> TotalBytesProperty =
        AvaloniaProperty.Register<DownloadProgressControl, long>(nameof(TotalBytes), -1L);

    /// <summary>不确定态（总量未知时百分比恒为 0，画成 0% 会像卡死）。</summary>
    public static readonly StyledProperty<bool> IsIndeterminateProperty =
        AvaloniaProperty.Register<DownloadProgressControl, bool>(nameof(IsIndeterminate));

    private readonly ProgressBar _bar;
    private readonly TextBlock _text;

    /// <summary>进度百分比。</summary>
    public int Percent
    {
        get => GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    /// <summary>已接收字节数。</summary>
    public long ReceivedBytes
    {
        get => GetValue(ReceivedBytesProperty);
        set => SetValue(ReceivedBytesProperty, value);
    }

    /// <summary>总字节数。</summary>
    public long TotalBytes
    {
        get => GetValue(TotalBytesProperty);
        set => SetValue(TotalBytesProperty, value);
    }

    /// <summary>是否走不确定态。</summary>
    public bool IsIndeterminate
    {
        get => GetValue(IsIndeterminateProperty);
        set => SetValue(IsIndeterminateProperty, value);
    }

    /// <summary>构造进度条控件（内部条与文案都绑定到本控件的依赖属性）。</summary>
    public DownloadProgressControl()
    {
        _bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 18 };
        // 决策：内部控件绑定到自身属性（控件封装，外部只设 Percent/字节数）。
        _bar.Bind(ProgressBar.ValueProperty, new Binding { Source = this, Path = nameof(Percent) });
        _bar.Bind(ProgressBar.IsIndeterminateProperty, new Binding { Source = this, Path = nameof(IsIndeterminate) });

        _text = new TextBlock
        {
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
            IsVisible = false,
        };
        _text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.TextSecondary"));

        var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };
        Grid.SetRow(_bar, 0);
        Grid.SetRow(_text, 1);
        panel.Children.Add(_bar);
        panel.Children.Add(_text);
        Content = panel;
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PercentProperty
            || change.Property == ReceivedBytesProperty
            || change.Property == TotalBytesProperty)
        {
            UpdateText();
        }
    }

    private void UpdateText()
    {
        var text = Compose(Percent, ReceivedBytes, TotalBytes);
        _text.Text = text;
        _text.IsVisible = text.Length > 0;
    }

    // 文案不本地化：百分比与字节单位跨语言通用，只有数字格式跟随当前区域。
    // 这样也不必为一句进度文案去改 31 个语言包（那才是真正的维护负担）。
    internal static string Compose(int percent, long received, long total)
    {
        if (received <= 0 && total <= 0)
            return string.Empty;

        if (total <= 0)
            return FormatBytes(received); // 总量未知：只说已收多少，别编一个假百分比

        return string.Format(CultureInfo.CurrentCulture, "{0}%  {1} / {2}",
            percent, FormatBytes(received), FormatBytes(total));
    }

    /// <summary>字节数转可读文本（1 KB = 1024 B；小于 1 KB 时不带小数）。</summary>
    internal static string FormatBytes(long bytes)
    {
        if (bytes < 0)
            return "-";

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? string.Format(CultureInfo.CurrentCulture, "{0} {1}", bytes, units[unit])
            : string.Format(CultureInfo.CurrentCulture, "{0:0.#} {1}", value, units[unit]);
    }
}
