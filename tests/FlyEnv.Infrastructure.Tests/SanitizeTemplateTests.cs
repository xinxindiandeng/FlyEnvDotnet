using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// SanitizeTemplate 契约测试：白名单字符保留，路径分隔符/注入字符剔除，空输入安全。
/// </summary>
public class SanitizeTemplateTests
{
    [Theory(DisplayName = "保留白名单字符（字母数字 . - _）")]
    [InlineData("good-name_1.2", "good-name_1.2")]
    [InlineData("php", "php")]
    public void Sanitize_KeepsAllowed(string input, string expected)
        => SanitizeTemplate.Sanitize(input).Should().Be(expected);

    [Fact(DisplayName = "剔除空白与路径分隔符（点号属白名单保留）")]
    public void Sanitize_StripsDangerous()
        => SanitizeTemplate.Sanitize("ph ../p\\x").Should().Be("ph..px");

    [Fact(DisplayName = "空/空白输入返回空")]
    public void Sanitize_NullOrEmpty_ReturnsEmpty()
    {
        SanitizeTemplate.Sanitize(null).Should().BeEmpty();
        SanitizeTemplate.Sanitize("   ").Should().BeEmpty();
    }
}
