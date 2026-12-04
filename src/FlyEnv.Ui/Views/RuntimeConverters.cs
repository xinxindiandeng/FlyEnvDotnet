using System;
using System.Globalization;
using Avalonia.Data.Converters;
using FlyEnv.Core.Lifecycle;

namespace FlyEnv.Ui;

/// <summary>服务管理页运行时字段转换器（UI 留 XAML，渲染逻辑留 cs）。</summary>
public sealed class RuntimeConverters : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var r = value as ServiceRuntimeEntry;
        switch (parameter as string)
        {
            case "summary": // 顶部摘要：PID · 版本
                return r is null ? UiStrings.StatusStopped
                    : string.Format(CultureInfo.CurrentCulture, UiStrings.ServicePid, r.Pid, r.Version);
            case "ports": // 端口列表
                return r is { Ports.Count: > 0 }
                    ? string.Format(CultureInfo.CurrentCulture, UiStrings.ServicePorts, string.Join(", ", r.Ports))
                    : string.Empty;
            case "health":
                return r is null ? UiStrings.StatusStopped : UiStrings.ModuleRunning;
            case "pid":
                return r is null ? "—" : r.Pid.ToString();
            case "portsValue":
                return r is { Ports.Count: > 0 } ? string.Join(", ", r.Ports) : "—";
            case "version":
                return string.IsNullOrEmpty(r?.Version) ? "—" : r.Version;
            default:
                return value;
        }
    }

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}
