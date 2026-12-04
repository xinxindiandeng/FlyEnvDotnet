using FluentAssertions;
using FlyEnv.Core.Sites;
using Xunit;

namespace FlyEnv.Core.Tests;

/// <summary>
/// 站点名校验契约：必须同时满足「合法主机名」与「合法文件名」。
/// 站点名会进文件路径（{name}.conf/.pem/.key）、nginx 指令（server_name）与 hosts 行，
/// 因此这里的每条拒绝用例都对应一个真实注入面。
/// </summary>
public class SiteNameValidatorTests
{
    [Theory(DisplayName = "合法站点名")]
    [InlineData("demo.test")]
    [InlineData("a")]
    [InlineData("my-site.local")]
    [InlineData("my_site.local")]
    [InlineData("sub.domain.example.com")]
    [InlineData("127.0.0.1")]
    [InlineData("xn--fiqs8s.test")]
    public void Valid_names_accepted(string name)
        => SiteNameValidator.IsValid(name).Should().BeTrue();

    [Theory(DisplayName = "非法站点名（路径穿越/注入/文件名非法）")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../../evil")]              // 路径穿越
    [InlineData("..\\..\\evil")]            // Windows 路径穿越
    [InlineData("a/b")]                     // 路径分隔符
    [InlineData("a b")]                     // 空白
    [InlineData("a.test\n0.0.0.0 evil.test")] // hosts 行注入
    [InlineData("a.test;root /;")]          // nginx 指令注入
    [InlineData("a.test{")]                 // nginx 块注入
    [InlineData("a.test\"")]                // 引号
    [InlineData("*.wild.test")]             // 通配符：Windows 文件名非法
    [InlineData("C:evil.test")]             // 盘符/ADS
    [InlineData(".hidden.test")]            // 首字符为点
    [InlineData("trail.test.")]             // 尾字符为点
    [InlineData("-lead.test")]              // 段首连字符
    [InlineData("trail-.test")]             // 段尾连字符
    [InlineData("a..b")]                    // 空段
    public void Invalid_names_rejected(string? name)
        => SiteNameValidator.IsValid(name).Should().BeFalse();

    [Fact(DisplayName = "超长（>253）拒绝；单段 >63 拒绝")]
    public void Length_limits_enforced()
    {
        SiteNameValidator.IsValid(new string('a', 64) + ".test").Should().BeFalse("单段超过 63");
        SiteNameValidator.IsValid(string.Join('.', Enumerable.Repeat("abcdefghij", 26))).Should().BeFalse("总长超过 253");
    }

    [Fact(DisplayName = "Ensure：非法名抛 ArgumentException")]
    public void Ensure_throws_on_invalid()
    {
        var act = () => SiteNameValidator.Ensure("../evil");
        act.Should().Throw<ArgumentException>();
        SiteNameValidator.Ensure("ok.test"); // 合法不抛
    }
}
