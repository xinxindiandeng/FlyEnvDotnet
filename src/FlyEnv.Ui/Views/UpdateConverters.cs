using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace FlyEnv.Ui;

/// <summary>更新页显示文本转换（current/available/pending；UI 留 XAML，格式化逻辑留 cs）。</summary>
public sealed class UpdateTextConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (parameter as string) switch
        {
            "current" => $"{UiStrings.UpdateCurrent}: {value}",
            "available" => value is null ? string.Empty : $"{UiStrings.UpdateAvailable}: {value}",
            "pending" => value is null ? string.Empty : $"{UiStrings.UpdateReady} ({value})",
            _ => value,
        };

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>非 null → true（IsEnabled 等）。</summary>
public sealed class IsNotNullConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not null;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>string ↔ int（端口输入；解析失败回退默认 80）。</summary>
public sealed class StringToIntConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value?.ToString() ?? string.Empty;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => int.TryParse(value as string, out var p) ? p : 80;
}
