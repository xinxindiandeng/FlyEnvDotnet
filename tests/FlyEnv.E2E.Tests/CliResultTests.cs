namespace FlyEnv.E2ETests;

/// <summary>
/// 失败诊断信息的整形（<see cref="CliResult.Squeeze"/>）。
/// </summary>
/// <remarks>
/// 为什么要给"日志整形"单独写测试：这一层出错的代价不是崩，而是**红了却查不出原因**。
/// 实测代价——一次 e2e 失败，CI 注解里 3000 字符预算被几百个同值的 "0%"
/// （进度条用 <c>\r</c> 反复覆盖同一行，捕获下来是几百段拼接）全部吃光，
/// 真正的错误正文一个字都没留下，只能盲猜或重跑（重跑要再下几百 MB）。
/// 所以这两个断言不是形式主义：它们保证"错误永远在消息里"。
/// </remarks>
public sealed class CliResultTests
{
    /// <summary>每行只保留最后一次写下的内容（<c>\r</c> 覆盖语义）。</summary>
    [Fact]
    public void Squeeze_KeepsOnlyTheLastWriteOfEachLine()
    {
        const string Raw = "\r  下载 0%\r  下载 0%\r  下载 35%\n安装失败：sha256 mismatch\n";

        CliResult.Squeeze(Raw).Should().Be("  下载 35%\n安装失败：sha256 mismatch\n");
    }

    /// <summary>没有 <c>\r</c> 时原样返回（不要顺手改动正常输出）。</summary>
    [Fact]
    public void Squeeze_LeavesPlainTextUntouched()
    {
        const string Plain = "line1\nline2";

        CliResult.Squeeze(Plain).Should().Be(Plain);
    }

    /// <summary>CRLF 行尾是换行符，不是"覆盖刷新"——不能被当成空行整行吞掉。</summary>
    /// <remarks>
    /// 这条是回归用例：首版实现只看"最后一个 \r 之后的内容"，于是 "abc\r\n" 的正文
    /// 被当成空串，而 <see cref="CliResult.All"/> 用的正是 <see cref="Environment.NewLine"/>
    /// （Windows 上是 CRLF）——等于每一条输出都会消失。CI 的 windows 腿当场红了，
    /// 而 linux 腿是绿的（那边 NewLine 就是 \n），这个平台差异正是它第一次没被发现的原因。
    /// </remarks>
    [Fact]
    public void Squeeze_KeepsContentOfCrlfLines()
    {
        const string Raw = "\r  下载 0%\r  下载 35%\r\n错误：sha256 不匹配\r\n";

        CliResult.Squeeze(Raw).Should().Be("  下载 35%\n错误：sha256 不匹配\n");
    }

    /// <summary>刷屏之后的那句错误，必须仍然出现在失败消息里。</summary>
    [Fact]
    public void EnsureSuccess_KeepsRealErrorInsideTheLengthBudget()
    {
        // 真实形态：进度刷屏在 stdout，错误在 stderr（两者由 Environment.NewLine 拼接）。
        var spam = string.Concat(Enumerable.Repeat("\r  下载 0%", 400));
        var result = new CliResult("flyenv pkg install mysql 1.0", 1, spam, "错误：sha256 不匹配");

        var failure = Assert.Throws<InvalidOperationException>(() => result.EnsureSuccess("安装 mysql"));

        failure.Message.Should().Contain("sha256 不匹配", "错误正文被刷屏挤掉了，这条门禁就白设了");
    }

    /// <summary>成功时不抛异常（整形不该改变成功语义）。</summary>
    [Fact]
    public void EnsureSuccess_ReturnsSelf_WhenExitCodeIsZero()
    {
        var result = new CliResult("flyenv pkg list", 0, "ok", string.Empty);

        result.EnsureSuccess("列出包").Should().BeSameAs(result);
    }
}
