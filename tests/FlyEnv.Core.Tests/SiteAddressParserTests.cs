using FluentAssertions;
using FlyEnv.Core.Sites;

namespace FlyEnv.Core.Tests;

/// <summary>
/// 站点域名输入解析（对照上游 Host/Edit.vue 的 applyPortFromName）：
/// 用户会把浏览器地址栏里的整串粘进来，`http://demo.test:8080/` 必须能建出 `demo.test` + 8080。
/// </summary>
public sealed class SiteAddressParserTests
{
    [Theory(DisplayName = "解析：URL/端口/大小写/路径 → 主机名 + 端口")]
    [InlineData("demo.test", "demo.test", null)]
    [InlineData("  demo.test  ", "demo.test", null)]
    [InlineData("DEMO.TEST", "demo.test", null)]
    [InlineData("demo.test:8080", "demo.test", 8080)]
    [InlineData("http://demo.test:8080/", "demo.test", 8080)]
    [InlineData("https://demo.test", "demo.test", null)]
    [InlineData("http://demo.test/path/a?x=1#f", "demo.test", null)]
    [InlineData("demo.test/", "demo.test", null)]
    [InlineData("//demo.test:81", "demo.test", 81)]
    [InlineData("http://user:pw@demo.test:81/x", "demo.test", 81)]
    [InlineData("localhost:8080", "localhost", 8080)]
    [InlineData("a.b.c.test:65535", "a.b.c.test", 65535)]
    public void TryParse_Valid_ReturnsHostAndPort(string raw, string name, int? port)
    {
        SiteAddressParser.TryParse(raw, out var address, out var error).Should().BeTrue();

        error.Should().Be(SiteAddressError.None);
        address.Name.Should().Be(name);
        address.Port.Should().Be(port);
    }

    [Theory(DisplayName = "解析失败：空串 / 只有协议 / 端口非法")]
    [InlineData("", SiteAddressError.Empty)]
    [InlineData("   ", SiteAddressError.Empty)]
    [InlineData("http://", SiteAddressError.Empty)]
    [InlineData("http:///path", SiteAddressError.Empty)]
    [InlineData("demo.test:0", SiteAddressError.BadPort)]
    [InlineData("demo.test:70000", SiteAddressError.BadPort)]
    [InlineData("demo.test:abc", SiteAddressError.BadPort)]
    [InlineData("demo.test:", SiteAddressError.BadPort)]
    [InlineData("demo.test:-1", SiteAddressError.BadPort)]
    public void TryParse_Invalid_FailsWithReason(string raw, SiteAddressError expected)
    {
        SiteAddressParser.TryParse(raw, out _, out var error).Should().BeFalse();

        error.Should().Be(expected);
    }

    /// <summary>
    /// 解析成功 ≠ 域名合法：解析只负责拆形状，字符集仍由 SiteNameValidator 判。
    /// 两层分工不能混——否则把 `../evil` 这类东西当成"合法地址"放过去。
    /// </summary>
    [Fact(DisplayName = "解析成功但域名非法：../evil 仍被 SiteNameValidator 拒绝")]
    public void TryParse_ThenValidator_RejectsPathTraversal()
    {
        SiteAddressParser.TryParse("http://../evil:8080/", out var address, out _).Should().BeTrue();
        address.Name.Should().Be("..");

        SiteNameValidator.IsValid(address.Name).Should().BeFalse();
    }

    /// <summary>
    /// 没有协议头时**不**替用户截断路径：`a/b` 原样留下，由校验层报"域名无效"。
    /// 静默截成 `a` 会建出一个用户没要的站点（他要建哪个只有他自己知道）。
    /// </summary>
    [Theory(DisplayName = "无协议头的路径分隔符 → 原样保留（交校验层拒绝）")]
    [InlineData("a/b")]
    [InlineData("../../evil")]
    [InlineData("demo.test/admin")]
    public void TryParse_NoScheme_KeepsPathSeparators(string raw)
    {
        SiteAddressParser.TryParse(raw, out var address, out _).Should().BeTrue();

        address.Name.Should().Contain("/");
        SiteNameValidator.IsValid(address.Name).Should().BeFalse();
    }

    /// <summary>手滑多打一个结尾斜杠是常见输入，容忍它（只删结尾斜杠，不动中间）。</summary>
    [Fact(DisplayName = "demo.test/ → 去掉结尾斜杠")]
    public void TryParse_TrailingSlashOnly_Stripped()
    {
        SiteAddressParser.TryParse("demo.test//", out var address, out _).Should().BeTrue();

        address.Name.Should().Be("demo.test");
    }
}
