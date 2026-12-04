using System.Globalization;
using System.Text.RegularExpressions;
using FlyEnv.Ui;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 图标层判据（v2）：字形**数据**必须合法、模块标记必须**按规则派生**。
///
/// 为什么只测数据不测渲染：本工程没有 Avalonia 渲染宿主，<c>Geometry.Parse</c> 会抛
/// 「Unable to locate IPlatformRenderInterface」。所以这里用纯字符串判据——
/// 命令字母白名单 + 坐标必须落在 0..16 的绘制网格内。
/// 「是否真的画出来了」由视觉门禁（tools/ui-visual-gate.sh）逐像素背书，两者分工明确：
/// 单测拦住"数据写错"，截图拦住"数据对但没渲染"（FLY1505）。
/// </summary>
public class ModuleIconTests
{
    private const string AllowedCommands = "MmLlHhVvCcSsQqTtAaZz";

    [Fact]
    public void GlyphTable_IsNotEmpty()
        => Assert.NotEmpty(IconGlyphs.All);

    [Fact]
    public void GlyphPaths_UseOnlyValidCommandsAndStayInsideGrid()
    {
        foreach (var (key, data) in IconGlyphs.All)
        {
            Assert.True(data.TrimStart().StartsWith('M'), key + " 未以 M 起手");

            foreach (Match letter in Regex.Matches(data, "[A-Za-z]"))
                Assert.True(AllowedCommands.Contains(letter.Value[0], StringComparison.Ordinal),
                    key + " 含非法命令 " + letter.Value);

            // 16×16 网格：坐标越过边界时图标会被裁掉一角，而界面上只表现为"图标怪"，
            // 很难反查到是哪条数据写错了。
            foreach (Match number in Regex.Matches(data, @"-?\d+(?:\.\d+)?"))
            {
                var value = double.Parse(number.Value, CultureInfo.InvariantCulture);
                Assert.InRange(value, 0, 16);
            }
        }
    }

    [Fact]
    public void GlyphKeys_AreUniqueAndNamespaced()
    {
        var keys = IconGlyphs.All.Keys.ToArray();
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, k => Assert.StartsWith("page:", k, StringComparison.Ordinal));
    }

    [Fact]
    public void GlyphLookup_UnknownKeyIsNull()
    {
        Assert.Null(IconGlyphs.For(null));
        Assert.Null(IconGlyphs.For(string.Empty));
        Assert.Null(IconGlyphs.For("page:does-not-exist"));
    }

    [Theory]
    [InlineData("nginx", "NG")]
    [InlineData("Git", "GI")]
    [InlineData("mariadb", "MA")]
    [InlineData("mongodb", "MO")]
    [InlineData("n8n", "N8")]
    [InlineData("swoole-cli", "SW")] // 跳过连字符
    [InlineData("站点管理", "站")]      // CJK 取首字（两个汉字在 24px 里放不下）
    [InlineData("Mkcert", "MK")]
    public void Monogram_DerivedFromName(string name, string expected)
        => Assert.Equal(expected, ModuleUiMeta.Monogram(name));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    [InlineData(null)]
    public void Monogram_DegradesToQuestionMark(string? name)
        => Assert.Equal("?", ModuleUiMeta.Monogram(name));

    [Theory]
    [InlineData("elasticsearch")]
    [InlineData("swoole-cli")]
    [InlineData("Claude Code")]
    [InlineData("GitHub Copilot CLI")]
    [InlineData("ZincSearch")]
    [InlineData("n8n")]
    public void Monogram_LongOrPunctuatedNames_StayWithinTwoChars(string name)
    {
        // 长名/带空格/带连字符的模块名必须能稳定落进 24px 底块（超过 2 字符会被裁掉）。
        var monogram = ModuleUiMeta.Monogram(name);
        Assert.InRange(monogram.Length, 1, 2);
        Assert.Equal(monogram.ToUpperInvariant(), monogram);
    }
}
