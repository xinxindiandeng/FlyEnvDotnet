using FluentAssertions;
using FlyEnv.Application.CustomerModules;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 自定义模块命令行切分：空白/引号/转义。
/// 目的：切分结果直接喂 ArgumentList，不能把整条命令当一个参数（否则 shell 语义错误）。
/// </summary>
public class CustomerCommandLineTests
{
    [Fact]
    public void Split_returns_empty_for_blank_input()
    {
        CustomerCommandLine.Split(null).Should().BeEmpty();
        CustomerCommandLine.Split("   ").Should().BeEmpty();
    }

    [Fact]
    public void Split_splits_on_whitespace()
    {
        CustomerCommandLine.Split("php -v --ini").Should().Equal("php", "-v", "--ini");
    }

    [Fact]
    public void Split_keeps_quoted_argument_with_spaces()
    {
        CustomerCommandLine.Split("node \"C:\\my app\\run.js\" --port 3000")
            .Should().Equal("node", "C:\\my app\\run.js", "--port", "3000");
    }

    [Fact]
    public void Split_supports_single_quotes()
    {
        CustomerCommandLine.Split("./run.sh 'a b' c").Should().Equal("./run.sh", "a b", "c");
    }

    [Fact]
    public void Split_handles_escaped_quote_inside_double_quotes()
    {
        CustomerCommandLine.Split("echo \"say \\\"hi\\\"\"").Should().Equal("echo", "say \"hi\"");
    }

    [Fact]
    public void Split_collapses_multiple_spaces_between_tokens()
    {
        CustomerCommandLine.Split("a    b\t\tc").Should().Equal("a", "b", "c");
    }

    [Fact]
    public void Split_keeps_empty_quoted_argument()
    {
        // "" 是显式空参数，不能被当成无参数丢弃。
        CustomerCommandLine.Split("cmd \"\"").Should().Equal("cmd", string.Empty);
    }
}
