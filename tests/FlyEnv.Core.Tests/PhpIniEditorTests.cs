using System.Linq;
using FluentAssertions;
using FlyEnv.Core.Utilities;
using Xunit;

namespace FlyEnv.Core.Tests;

/// <summary>
/// PhpIniEditor 契约测试（FUNC-04 PHP 扩展管理数据面）：
/// 解析（extension/zend_extension/注释行/空白容忍）与启停重写（去注释/加注释/原样保留）。
/// </summary>
public class PhpIniEditorTests
{
    [Fact(DisplayName = "Parse：识别已启用/已注释/两类指令/空白与缩进容忍")]
    public void Parse_DetectsDirectives()
    {
        var ini =
            "extension_dir=\"ext\"\n" +
            "[PHP]\n" +
            "extension=php_curl.dll\n" +
            "extension = curl\n" +
            ";extension=php_mbstring.dll\n" +
            "; zend_extension=opcache\n" +
            "zend_extension=xdebug\n" +
            "max_execution_time=30\n";

        var lines = PhpIniEditor.Parse(ini);

        lines.Should().HaveCount(5);
        lines[0].Should().Match<PhpExtensionLine>(l => l.Name == "php_curl" && l.Kind == PhpExtensionKind.Extension && l.Enabled && !l.WasComment);
        lines[1].Should().Match<PhpExtensionLine>(l => l.Name == "curl" && l.Enabled); // 带空格 = 容忍
        lines[2].Should().Match<PhpExtensionLine>(l => l.Name == "php_mbstring" && !l.Enabled && l.WasComment);
        lines[3].Should().Match<PhpExtensionLine>(l => l.Name == "opcache" && l.Kind == PhpExtensionKind.ZendExtension && !l.Enabled);
        lines[4].Should().Match<PhpExtensionLine>(l => l.Name == "xdebug" && l.Kind == PhpExtensionKind.ZendExtension && l.Enabled);
    }

    [Fact(DisplayName = "Parse：值含路径只取文件名；行尾注释被剥离")]
    public void Parse_NormalizesValueAndStripsInlineComment()
    {
        var ini = "extension=ext/php_pdo.dll ; pdo driver\nzend_extension=\"C:\\php\\ext\\opcache\"\n";

        var lines = PhpIniEditor.Parse(ini);

        lines.Should().HaveCount(2);
        lines[0].Name.Should().Be("php_pdo");
        lines[0].RawValue.Should().Be("ext/php_pdo.dll");
        lines[1].Name.Should().Be("opcache");
    }

    [Fact(DisplayName = "ApplyEnabled(启用)：注释行去注释，其它行原样保留")]
    public void ApplyEnabled_EnablesCommentLine_PreservesOthers()
    {
        var ini = "extension_dir=\"ext\"\n;extension=php_mbstring.dll\nmax_execution_time=30\n";

        var next = PhpIniEditor.ApplyEnabled(ini, l => l.Name == "php_mbstring", enabled: true);

        next.Should().Be("extension_dir=\"ext\"\n;extension=php_mbstring.dll\nmax_execution_time=30\n".Replace(
            ";extension=php_mbstring.dll", "extension=php_mbstring.dll"));
        PhpIniEditor.Parse(next).Should().Contain(l => l.Name == "php_mbstring" && l.Enabled);
    }

    [Fact(DisplayName = "ApplyEnabled(禁用)：启用行加注释，不触碰同名注释行外的其它行")]
    public void ApplyEnabled_DisablesActiveLine()
    {
        var ini = "extension=curl\n;extension=curl ; already noted\nmax_execution_time=30\n";

        var next = PhpIniEditor.ApplyEnabled(ini, l => l.Name == "curl" && l.Enabled, enabled: false);

        next.Should().Be(";extension=curl\n;extension=curl ; already noted\nmax_execution_time=30\n");
        PhpIniEditor.Parse(next).Should().NotContain(l => l.Name == "curl" && l.Enabled);
    }

    [Fact(DisplayName = "ApplyEnabled：未命中任何行 → 内容原样（引用相等）")]
    public void ApplyEnabled_NoMatch_ReturnsOriginal()
    {
        const string ini = "[PHP]\nextension=curl\n";

        var next = PhpIniEditor.ApplyEnabled(ini, l => l.Name == "nothing", enabled: true);

        next.Should().BeSameAs(ini);
    }

    [Fact(DisplayName = "ApplyEnabled：CRLF 文件保持 CRLF 行尾")]
    public void ApplyEnabled_PreservesCrlf()
    {
        var ini = "[PHP]\r\nextension=curl\r\n;extension=mbstring\r\n";

        var next = PhpIniEditor.ApplyEnabled(ini, l => l.Name == "mbstring", enabled: true);

        next.Should().Be("[PHP]\r\nextension=curl\r\nextension=mbstring\r\n");
    }

    [Fact(DisplayName = "HasEnabled：同名已启用判定（启停去重展示依据）")]
    public void HasEnabled_DetectsEnabledByNameAndKind()
    {
        var lines = PhpIniEditor.Parse("extension=curl\n;extension=curl\nzend_extension=opcache\n");

        PhpIniEditor.HasEnabled(lines, "curl", PhpExtensionKind.Extension).Should().BeTrue();
        PhpIniEditor.HasEnabled(lines, "mbstring", PhpExtensionKind.Extension).Should().BeFalse();
        PhpIniEditor.HasEnabled(lines, "opcache", PhpExtensionKind.ZendExtension).Should().BeTrue();
        PhpIniEditor.HasEnabled(lines, "opcache", PhpExtensionKind.Extension).Should().BeFalse();
    }
}
