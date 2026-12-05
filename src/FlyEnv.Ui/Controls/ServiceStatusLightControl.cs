using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using FlyEnv.Core.Events;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 服务状态灯组件（X4 / 健康矩阵雏形）：只画圆点，颜色映射运行态。
/// Running=绿、Adopted=蓝、Starting/Stopping=橙、Crashed=红、其余=灰。
/// </summary>
/// <remarks>
/// 圆点色经<b>按状态重绑</b>的 <c>DynamicResource</c> 取（而非转换器算出的固定画刷）：
/// 转换器只在 State 变化时求值一次，主题切到深色后圆点会留着浅色值——那正是 FLY1501 的形态。
/// 重绑后 State 与主题任一变化都能拿到正确颜色，且控件无需订阅/退订事件。
/// <para>
/// 不再自带文字：原实现把 <see cref="State"/> 直接绑到 TextBlock，显示的是枚举名（"Running"），
/// 既绕过 i18n 又与调用方紧随其后的状态摘要重复。灯只管灯，文案归调用方。
/// </para>
/// </remarks>
public sealed class ServiceStatusLightControl : UserControl
{
    /// <summary>运行状态依赖属性（null=未运行/未知）。</summary>
    public static readonly StyledProperty<ServiceRunState?> StateProperty =
        AvaloniaProperty.Register<ServiceStatusLightControl, ServiceRunState?>(nameof(State));

    /// <summary>运行状态。</summary>
    public ServiceRunState? State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private readonly Border _dot;

    /// <summary>构造状态灯（10px 圆形色点）。</summary>
    public ServiceStatusLightControl()
    {
        _dot = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Content = _dot;
        ApplyState();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty)
            ApplyState();
    }

    // 状态 → 圆点色键（健康矩阵雏形：绿=健康、蓝=接管、橙=过渡、红=崩溃、灰=停止）。
    private void ApplyState()
    {
        var key = State switch
        {
            ServiceRunState.Running => "Brush.Success",
            ServiceRunState.Adopted => "Brush.Info",
            ServiceRunState.Starting or ServiceRunState.Stopping => "Brush.Warning",
            ServiceRunState.Paused => "Brush.Warning",
            ServiceRunState.Crashed => "Brush.Danger",
            _ => "Brush.TextSecondary",
        };
        _dot.Bind(Border.BackgroundProperty, new DynamicResourceExtension(key));
    }
}
