using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using FlyEnv.Core.Events;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui;

/// <summary>
/// 服务总览行状态转换器（状态点颜色 + 状态文本）。
/// 输入为行数据上下文 <see cref="ModuleItem"/>（含 IsInstalled/Runtime），避免在 XAML 叠多层绑定。
/// </summary>
public sealed class OverviewStateBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var item = value as ModuleItem;
        var state = item?.Runtime?.State;
        return state switch
        {
            ServiceRunState.Running => UiTheme.Success,
            ServiceRunState.Adopted => UiTheme.Info,
            ServiceRunState.Starting or ServiceRunState.Stopping => UiTheme.Warning,
            ServiceRunState.Paused => UiTheme.Warning,
            ServiceRunState.Crashed => UiTheme.Danger,
            _ => UiTheme.TextSecondary,
        };
    }

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>分类枚举 → 本地化分组头文本（UiStrings.CategoryName）。</summary>
public sealed class CategoryHeaderConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is ModuleCategory category ? UiStrings.CategoryName(category.ToString()) : string.Empty;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>服务总览行状态文本（未安装/运行中/启动中/停止中/已崩溃/已接管/已停止）。</summary>
public sealed class OverviewStateTextConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var item = value as ModuleItem;
        if (item is null || !item.IsInstalled)
            return UiStrings.OverviewRunStateNotInstalled;
        return item.Runtime?.State switch
        {
            ServiceRunState.Running => UiStrings.OverviewRunStateRunning,
            ServiceRunState.Starting => UiStrings.OverviewRunStateStarting,
            ServiceRunState.Stopping => UiStrings.OverviewRunStateStopping,
            ServiceRunState.Crashed => UiStrings.OverviewRunStateCrashed,
            ServiceRunState.Adopted => UiStrings.OverviewRunStateAdopted,
            // 暂停必须有自己的文案：写成「已停止」会让用户以为端口空了、去点启动然后撞端口。
            ServiceRunState.Paused => UiStrings.OverviewRunStatePaused,
            _ => UiStrings.OverviewRunStateStopped,
        };
    }

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}

/// <summary>扩展启用状态色（true=Success 绿 / false=TextSecondary 灰；FUNC-04 扩展开关列表）。</summary>
public sealed class ExtensionStateBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? UiTheme.Success : UiTheme.TextSecondary;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
}
