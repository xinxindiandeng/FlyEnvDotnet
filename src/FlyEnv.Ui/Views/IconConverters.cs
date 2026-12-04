using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace FlyEnv.Ui;

/// <summary>
/// 字形键 → 几何（XAML 绑定用）。键解析与缓存都在 <see cref="IconGlyphs"/> 里，
/// 这里只做"字符串 → Geometry"的桥接，避免视图模型引用 Avalonia 图形类型。
/// </summary>
public sealed class IconPathConverter : IValueConverter
{
    /// <summary>单例（XAML 里以静态资源引用；无状态，可共享）。</summary>
    public static readonly IconPathConverter Instance = new();

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => IconGlyphs.For(value as string);

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("字形单向绑定，不支持回写。");
}
