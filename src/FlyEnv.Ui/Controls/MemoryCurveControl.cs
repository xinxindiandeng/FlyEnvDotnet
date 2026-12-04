using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 内存曲线控件（X4 诊断中心 / P4 步骤 5）。
/// 自绘轻量折线图：X=距现在分钟（右端=现在），Y=RSS MB；含坐标轴与量程标注。
/// 输入为已投影的 <see cref="Point"/> 列表（X=MinutesAgo，Y=MB）——控件不依赖 VM 类型，
/// 投影转换在消费方绑定处完成（保持 Controls 层与 ViewModels 解耦）。
/// ponytail: 自绘而非引图表库——单曲线场景够用；升级路径：多序列/交互取值时换 Charts 组件。
/// </summary>
public sealed class MemoryCurveControl : Control
{
    /// <summary>曲线点集依赖属性（null/空=无数据，仅画空坐标轴）。</summary>
    public static readonly StyledProperty<IReadOnlyList<Point>?> PointsProperty =
        AvaloniaProperty.Register<MemoryCurveControl, IReadOnlyList<Point>?>(nameof(Points));

    /// <summary>曲线点集（X=距现在分钟，Y=MB；升序时间即 X 递减）。</summary>
    public IReadOnlyList<Point>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    private readonly UiThemeScope _theme;

    /// <summary>构造曲线控件（订阅主题切换 → 重绘刷新色板）。</summary>
    public MemoryCurveControl()
    {
        _theme = new UiThemeScope(InvalidateVisual);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _theme.Dispose();
    }

    static MemoryCurveControl() =>
        PointsProperty.Changed.AddClassHandler<MemoryCurveControl>(static (c, _) => c.InvalidateVisual());

    // 绘图区内边距：左留量程文本、下留时间标注、上/右留呼吸空间。
    private const double LeftPad = 44, BottomPad = 18, Pad = 8;

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width < LeftPad + Pad || size.Height < Pad + BottomPad)
            return; // 尺寸未就绪：跳过本帧。

        var plot = new Rect(LeftPad, Pad, size.Width - LeftPad - Pad, size.Height - Pad - BottomPad);

        // 坐标轴（主题边框色，L 形）。
        var axisPen = new Pen(UiTheme.Border, 1);
        context.DrawLine(axisPen, plot.BottomLeft, plot.TopLeft);
        context.DrawLine(axisPen, plot.BottomLeft, plot.BottomRight);

        var pts = Points;
        if (pts is not { Count: > 0 })
            return; // 空数据：只画坐标轴（占位文本由 View 叠加）。

        // 量程：X 0..max(1, 最大距现在分钟)；Y 0..max(1, 峰值×1.1)（顶部留 10% 空间）。
        var maxX = Math.Max(1, pts.Max(p => p.X));
        var maxY = Math.Max(1, pts.Max(p => p.Y) * 1.1);

        var pen = new Pen(UiTheme.Curve, 1.5);
        var hasPrev = false;
        var prev = default(Point);
        foreach (var p in pts)
        {
            // X=0（现在）映射到绘图区右端，向左展开为历史方向。
            var x = plot.Right - p.X / maxX * plot.Width;
            var y = plot.Bottom - p.Y / maxY * plot.Height;
            if (hasPrev)
                context.DrawLine(pen, prev, new Point(x, y));
            prev = new Point(x, y);
            hasPrev = true;
        }

        // 量程标注：Y 轴峰值/零点（轴左侧右对齐）；X 轴「现在」（右下）/ 回看跨度（左下）。
        DrawLabel(context, $"{maxY:F0}", new Point(plot.Left, plot.Top - 12), alignRight: true);
        DrawLabel(context, "0", new Point(plot.Left, plot.Bottom - 12), alignRight: true);
        DrawLabel(context, UiStrings.DiagNow, new Point(plot.Right, plot.Bottom + 2), alignRight: true);
        DrawLabel(context, string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.DiagMinutes, maxX),
            new Point(plot.Left, plot.Bottom + 2));
    }

    // 主题小号标注文本（量程/时间轴共用；色经 UiTheme.TextSecondary）。
    // alignRight：MaxTextWidth 约束 + Right 对齐（在左留白区内右对齐的排版捷径）。
    private static void DrawLabel(DrawingContext context, string text, Point origin, bool alignRight = false)
    {
        var ft = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            10,
            UiTheme.TextSecondary)
        {
            TextAlignment = alignRight ? TextAlignment.Right : TextAlignment.Left,
            MaxTextWidth = LeftPad - 6,
        };
        context.DrawText(ft, new Point(alignRight ? origin.X - LeftPad + 3 : origin.X, origin.Y));
    }
}
