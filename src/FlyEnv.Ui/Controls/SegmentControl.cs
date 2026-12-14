using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 分段页签控件（参考 FlyEnv 顶部分段胶囊 + 现代分段控件）。
/// 轨道为 SurfaceAlt 凹槽 + 1px 描边，选中项为强调色胶囊（文字用 OnAccent，深色下不糊），
/// 未选中项 hover 才亮一档；整条可横向滚动，窄窗口不裁切。
/// </summary>
public sealed class SegmentControl : UserControl, IDisposable
{
    private readonly List<Button> _buttons = new();
    private readonly Border _track;
    private readonly UiThemeScope _theme;
    private int _hoverIndex = -1;

    /// <summary>当前选中索引。</summary>
    public int SelectedIndex { get; private set; }

    /// <summary>选中变化事件（切换内容宿主）。</summary>
    public event Action<int>? SelectionChanged;

    public SegmentControl(IReadOnlyList<string> headers, int initial = 0)
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
        };
        for (var i = 0; i < headers.Count; i++)
        {
            var index = i;
            var btn = new Button
            {
                Content = headers[i],
                Padding = new Thickness(14, 6),
                MinHeight = 28,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(0),
                FontSize = 12.5,
            };
            btn.Click += (_, _) => Select(index);
            btn.PointerEntered += (_, _) => { _hoverIndex = index; UpdateVisual(); };
            btn.PointerExited += (_, _) => { _hoverIndex = -1; UpdateVisual(); };
            _buttons.Add(btn);
            bar.Children.Add(btn);
        }

        _track = new Border
        {
            Background = UiTheme.SurfaceAlt,
            BorderBrush = UiTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = bar,
        };

        // 页签条横向滚动：模块页签 + 扩展页签过多或窗口收窄时，水平可滚而不裁切（UI-08 窄窗口策略）。
        Content = new ScrollViewer
        {
            Content = _track,
            Margin = new Thickness(14, 10, 14, 4),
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

    // 选中=Accent（hover 不覆盖）；未选中= hover 时 HoverBackground，否则透明。
    private void UpdateVisual()
    {
        _track.Background = UiTheme.SurfaceAlt;
        _track.BorderBrush = UiTheme.Border;
        for (var i = 0; i < _buttons.Count; i++)
        {
            var selected = i == SelectedIndex;
            _buttons[i].Background = selected
                ? UiTheme.Accent
                : (i == _hoverIndex ? UiTheme.HoverBackground : Brushes.Transparent);
            _buttons[i].Foreground = selected
                ? UiTheme.OnAccent
                : (i == _hoverIndex ? UiTheme.TextPrimary : UiTheme.TextSecondary);
            _buttons[i].FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }
}
