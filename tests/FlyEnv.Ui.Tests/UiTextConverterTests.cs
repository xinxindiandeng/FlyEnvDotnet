using System.Globalization;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// UI 文本/转换器的纯函数单测：路径列表编解码 + 主题名显示。
/// 这类代码没有交互，但一旦出错就是「用户保存的路径在下次打开时变形/丢失」，
/// 或者主题下拉框显示成空白——都是静默的数据损坏，必须固定住。
/// </summary>
public sealed class UiTextConverterTests
{
    // ---- CustomerPathText：每行「名称|路径」 ----

    [Fact(DisplayName = "路径文本：无名称只写路径（不产生前导竖线）")]
    public void Format_WithoutName_WritesPathOnly()
    {
        var text = CustomerPathText.Format(new[]
        {
            new CustomerPathEntry { Path = "/var/www" },
        });

        text.Should().Be("/var/www");
    }

    [Fact(DisplayName = "路径文本：有名称写「名称|路径」")]
    public void Format_WithName_WritesNameAndPath()
    {
        var text = CustomerPathText.Format(new[]
        {
            new CustomerPathEntry { Name = "站点根", Path = "/var/www" },
        });

        text.Should().Be("站点根|/var/www");
    }

    [Fact(DisplayName = "路径文本：空文本 → 空集合（不是一条空路径）")]
    public void Parse_Empty_ReturnsEmpty()
    {
        CustomerPathText.Parse("").Should().BeEmpty();
        CustomerPathText.Parse("   ").Should().BeEmpty();
    }

    [Fact(DisplayName = "路径文本：无竖线行 → 只有路径")]
    public void Parse_NoPipe_PathOnly()
    {
        var entries = CustomerPathText.Parse("/var/www");

        entries.Should().ContainSingle();
        entries[0].Path.Should().Be("/var/www");
        entries[0].Name.Should().BeNullOrEmpty();
    }

    [Fact(DisplayName = "路径文本：路径本身含竖线 → 按首个竖线切分，路径不被截断")]
    public void Parse_PipeInsidePath_SplitsOnFirstOnly()
    {
        var entries = CustomerPathText.Parse("日志|/data/a|b.log");

        entries.Should().ContainSingle();
        entries[0].Name.Should().Be("日志");
        entries[0].Path.Should().Be("/data/a|b.log", "路径里的竖线要保留，否则文件定位不到");
    }

    [Fact(DisplayName = "路径文本：忽略空行与首尾空白")]
    public void Parse_SkipsBlankLinesAndTrims()
    {
        var entries = CustomerPathText.Parse("  a|/x \n\n   \n b|/y  ");

        entries.Should().HaveCount(2);
        entries[0].Name.Should().Be("a");
        entries[0].Path.Should().Be("/x");
        entries[1].Path.Should().Be("/y");
    }

    [Fact(DisplayName = "路径文本：Format → Parse 往返保真（保存后重开不能变形）")]
    public void RoundTrip_PreservesEntries()
    {
        var original = new[]
        {
            new CustomerPathEntry { Name = "站点", Path = "/var/www/site" },
            new CustomerPathEntry { Path = "C:\\data\\x.log" },
            new CustomerPathEntry { Name = "含竖线", Path = "/a|b" },
        };

        var parsed = CustomerPathText.Parse(CustomerPathText.Format(original));

        parsed.Should().HaveCount(3);
        parsed[0].Name.Should().Be("站点");
        parsed[0].Path.Should().Be("/var/www/site");
        parsed[1].Name.Should().BeNullOrEmpty();
        parsed[1].Path.Should().Be("C:\\data\\x.log");
        parsed[2].Path.Should().Be("/a|b");
    }

    // ---- ThemeNameConverter：主题枚举 → 下拉框文案 ----

    [Theory(DisplayName = "主题名：Light/Dark/System 各自映射到对应文案")]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.System)]
    public void ThemeName_MapsKnownModes(ThemeMode mode)
    {
        var converter = new ThemeNameConverter();

        var text = converter.Convert(mode, typeof(string), null, CultureInfo.CurrentCulture) as string;

        text.Should().NotBeNullOrWhiteSpace("下拉框不能出现空白项");
        text.Should().Be(mode switch
        {
            ThemeMode.Light => UiStrings.SettingsThemeLight,
            ThemeMode.Dark => UiStrings.SettingsThemeDark,
            _ => UiStrings.SettingsThemeSystem,
        });
    }

    [Fact(DisplayName = "主题名：未知值 → 回退「跟随系统」（不能显示空白）")]
    public void ThemeName_Unknown_FallsBackToSystem()
    {
        var converter = new ThemeNameConverter();

        var text = converter.Convert("not-a-theme", typeof(string), null, CultureInfo.CurrentCulture) as string;

        text.Should().Be(UiStrings.SettingsThemeSystem);
    }

    [Fact(DisplayName = "主题名：ConvertBack 原样返回（单向展示，不回写脏值）")]
    public void ThemeName_ConvertBack_PassesThrough()
    {
        var converter = new ThemeNameConverter();

        converter.ConvertBack("x", typeof(ThemeMode), null, CultureInfo.CurrentCulture)
            .Should().Be("x");
    }
}
