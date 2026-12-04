using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 本地包状态徽章组件（X4 复用控件，P7 步骤 6）。
/// 显示版本项的本地状态（已下载/已安装）；null=未下载 → 不渲染（空占位保持对齐）。
/// 复用 SourceBadgeControl 的 StyledProperty 封装模式。
/// </summary>
/// <remarks>
/// 配色走资源画刷（<c>Brush.BadgeXxxBackground/Text</c>）而非直接读 <see cref="UiTheme"/>：
/// 命令式控件在构造期快照语义色是 FLY1501 的成因（主题切换后颜色不刷新），
/// 而 <c>DynamicResource</c> 由 App 在主题变更时统一刷新，控件零订阅、无需 Dispose。
/// 同时底/字必须<b>成对</b>引用（FLY1502）：深色下把白字压在亮语义色上只有 2.0:1。
/// </remarks>
public sealed class PackageStateBadgeControl : UserControl
{
    /// <summary>包状态依赖属性（PackageState?；null=未下载）。</summary>
    public static readonly StyledProperty<PackageState?> StateProperty =
        AvaloniaProperty.Register<PackageStateBadgeControl, PackageState?>(nameof(State));

    /// <summary>包状态。</summary>
    public PackageState? State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private readonly Border _border;
    private readonly TextBlock _text;

    /// <summary>构造状态徽章（已下载=绿 / 已安装=蓝；null 隐藏）。</summary>
    public PackageStateBadgeControl()
    {
        _text = new TextBlock { Margin = new Thickness(6, 2, 6, 2), FontSize = 11 };
        _border = new Border
        {
            CornerRadius = new CornerRadius(4),
            Child = _text,
        };
        Content = _border;
        ApplyState();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty)
            ApplyState();
    }

    // 状态 → 文案 + 成对配色。文案在这里唯一决定：
    // 不再把 Text 绑到 State（枚举会有 ToString 兜底，英文枚举名会与本地化文案抢同一个属性）。
    private void ApplyState()
    {
        switch (State)
        {
            case PackageState.Downloaded:
                _text.Text = UiStrings.BadgeDownloaded;
                BindColors("Brush.BadgeSuccessBackground", "Brush.BadgeSuccessText");
                _border.IsVisible = true;
                break;
            case PackageState.Installed:
                _text.Text = UiStrings.BadgeInstalled;
                BindColors("Brush.BadgeInfoBackground", "Brush.BadgeInfoText");
                _border.IsVisible = true;
                break;
            default:
                _border.IsVisible = false; // null/其他 → 不渲染
                break;
        }
    }

    private void BindColors(string backgroundKey, string textKey)
    {
        _border.Bind(Border.BackgroundProperty, new DynamicResourceExtension(backgroundKey));
        _text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(textKey));
    }
}
