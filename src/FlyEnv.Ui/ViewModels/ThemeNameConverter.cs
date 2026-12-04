using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace FlyEnv.Ui;

/// <summary>主题枚举 → 中文名转换（XAML DataTemplate 用；独立文件供 XamlIl 类型解析）。</summary>
public sealed class ThemeNameConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value switch
        {
            ThemeMode.Light => UiStrings.SettingsThemeLight,
            ThemeMode.Dark => UiStrings.SettingsThemeDark,
            _ => UiStrings.SettingsThemeSystem,
        };

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}
