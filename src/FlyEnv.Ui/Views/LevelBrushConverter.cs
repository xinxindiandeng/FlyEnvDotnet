using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace FlyEnv.Ui;

/// <summary>日志级别 → 语义色（ERROR 红 / WARN 黄 / 其他灰）。</summary>
public sealed class LevelBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (value as string) switch
        {
            "ERROR" => UiTheme.Danger,
            "WARN" => UiTheme.Warning,
            _ => UiTheme.TextSecondary,
        };

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}
