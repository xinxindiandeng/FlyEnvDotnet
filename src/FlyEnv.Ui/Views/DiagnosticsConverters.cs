using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Data.Converters;
using Avalonia.Media;
using FlyEnv.Core.Monitoring;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui;

/// <summary>诊断页转换器集合（UI 留 XAML，值映射逻辑留 cs）。</summary>

/// <summary>健康状态 → 语义色（绿/橙/红/灰）。</summary>
public sealed class HealthStatusBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is HealthStatus s ? s switch
        {
            HealthStatus.Healthy => UiTheme.Success,
            HealthStatus.Degraded => UiTheme.Warning,
            HealthStatus.Unhealthy => UiTheme.Danger,
            _ => UiTheme.TextSecondary,
        } : UiTheme.TextSecondary;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>曲线投影：VM 点集 → 控件点集（X=距现在分钟，Y=MB）。</summary>
public sealed class MemoryCurveConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (value as IReadOnlyList<DiagnosticsViewModel.MemoryPoint>)?
            .Select(p => new Avalonia.Point(p.MinutesAgo, p.Megabytes)).ToList();

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>告警时间 → 本地 HH:mm:ss。</summary>
public sealed class ShortTimeConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DateTimeOffset d ? d.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture) : string.Empty;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>曲线点集非空 → true（曲线可见）。</summary>
public sealed class HasPointsConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is System.Collections.IList { Count: > 0 };

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>曲线点集为空 → true（无数据占位可见）。</summary>
public sealed class NoPointsConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not System.Collections.IList { Count: > 0 };

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}
