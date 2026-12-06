using Avalonia.Media;
using FlyEnv.Ui;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 徽章配色的可读性判据（FLY1502）：底与字必须成对，且两种主题下都过 WCAG AA 小字 4.5:1。
/// </summary>
/// <remarks>
/// 为什么需要这条测试：深色语义色是为"在深底上可见"而调亮的，把白字压上去只有 2.0:1——
/// 这类缺陷编译能过、结构单测能过，只有看图才发现。用对比度公式把它变成红灯，
/// 就不会等到"谁顺手换了色值"再靠肉眼回查。
/// <para>
/// 会临时切换全局 <see cref="UiTheme"/> 深浅态，结束时恢复原值（本类不与其他测试共享状态）。
/// </para>
/// </remarks>
public class ThemeBadgeContrastTests
{
    /// <summary>WCAG AA 正常文本最小对比度。</summary>
    private const double MinimumRatio = 4.5;

    /// <summary>徽章底/字对在浅色与深色下都必须可读。</summary>
    /// <param name="dark">true=深色主题。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Badge_pairs_are_readable_in_both_themes(bool dark)
    {
        var original = UiTheme.IsDark;
        try
        {
            UiTheme.SetDark(dark);

            AssertReadable("success", UiTheme.BadgeSuccessBackground, UiTheme.BadgeSuccessText);
            AssertReadable("info", UiTheme.BadgeInfoBackground, UiTheme.BadgeInfoText);
            AssertReadable("warning", UiTheme.BadgeWarningBackground, UiTheme.BadgeWarningText);
        }
        finally
        {
            // 恢复：UiTheme 是进程级单例，切换后不还原会污染同进程的其他渲染测试。
            UiTheme.SetDark(original);
        }
    }

    private static void AssertReadable(string name, IBrush background, IBrush foreground)
    {
        var ratio = ContrastRatio(ColorOf(background), ColorOf(foreground));
        Assert.True(
            ratio >= MinimumRatio,
            $"{name} 徽章对比度不足：{ratio:F2}:1（要求 ≥ {MinimumRatio}:1，当前主题 IsDark={UiTheme.IsDark}）");
    }

    private static Color ColorOf(IBrush brush)
        => brush is ISolidColorBrush solid
            ? solid.Color
            : throw new Xunit.Sdk.XunitException($"徽章色必须是实色画刷（实际 {brush.GetType().Name}）");

    // WCAG 2.x 相对亮度与对比度（与设计稿核算口径一致）。
    private static double ContrastRatio(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        var hi = Math.Max(la, lb);
        var lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double RelativeLuminance(Color color)
        => (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));

    private static double Channel(byte value)
    {
        var v = value / 255.0;
        return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }
}
