using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 分段页签控件（对齐 demo el-radio-button）。
/// 横向按钮组：选中项强调底色+白字；未选中 hover 浅底色。
/// hover 与选中协调：选中态始终 Accent（不被 hover 覆盖），未选中 hover 才变色。
/// </summary>
public sealed class SegmentControl : UserControl, IDisposable
{
    private readonly List<Button> _buttons = new();
    private readonly UiThemeScope _theme;
    private int _hoverIndex = -1;

    /// <summary>当前选中索引。</summary>
    public int SelectedIndex { get; private set; }

    /// <summary>选中变化事件（切换内容宿主）。</summary>
    public event Action<int>? SelectionChanged;

    public SegmentControl(IReadOnlyList<string> headers, int initial = 0)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(12, 10, 12, 2) };
        for (var i = 0; i < headers.Count; i++)
        {
            var index = i;
            var btn = new Button
            {
                Content = headers[i],
                Padding = new Thickness(14, 5),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                FontSize = 13,
            };
            btn.Click += (_, _) => Select(index);
            btn.PointerEntered += (_, _) => { _hoverIndex = index; UpdateVisual(); };
            btn.PointerExited += (_, _) => { _hoverIndex = -1; UpdateVisual(); };
            _buttons.Add(btn);
            bar.Children.Add(btn);
        }
        // 页签条横向滚动：模块页签 + 扩展页签过多或窗口收窄时，水平可滚而不裁切（UI-08 窄窗口策略）。
        Content = new ScrollViewer
        {
            Content = bar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _theme = new UiThemeScope(UpdateVisual);
        Select(initial);
    }

    public void Dispose() => _theme.Dispose();

    private void Select(int index)
    {
        if (index < 0 || index >= _buttons.Count)
            return;
        SelectedIndex = index;
        UpdateVisual();
        SelectionChanged?.Invoke(index);
    }

    // 选中=Accent（hover 不覆盖）；未选中= hover 时 HoverBackground，否则 Transparent。
    private void UpdateVisual()
    {
        for (var i = 0; i < _buttons.Count; i++)
        {
            var selected = i == SelectedIndex;
            _buttons[i].Background = selected
                ? UiTheme.Accent
                : (i == _hoverIndex ? UiTheme.HoverBackground : Brushes.Transparent);
            _buttons[i].Foreground = selected ? UiTheme.BadgeText : UiTheme.TextPrimary;
        }
    }
}
