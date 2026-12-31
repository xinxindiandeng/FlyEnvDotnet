using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using FlyEnv.Core.Errors;
using FlyEnv.Ui;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 状态栏失败文案的契约（审计 N-2 策略②）：**界面只显示本地化前缀 + 错误码，
/// 中文诊断正文进详情与日志**。
/// <para>
/// 为什么值得单测：这条规则一旦回退（有人顺手把 <c>Error.Message</c> 塞回状态栏），
/// 界面上看不出任何异常——只有非中文用户会发现「报错是中文」。这正是审计 N-2 的成因，
/// 所以要用测试把它钉住，而不是靠注释。
/// </para>
/// </summary>
public sealed class FailureTextTests
{
    [Fact]
    public void Describe_shows_code_and_keeps_message_as_detail()
    {
        var error = new ErrorEnvelope
        {
            Code = new ErrorCode("lifecycle.start.failed"),
            Message = "nginx 启动失败：端口 80 已被占用",
        };

        var (text, detail) = FailureText.Describe(UiStrings.ModuleStartFailed, error);

        text.Should().Contain("lifecycle.start.failed", "状态栏要给可检索的错误码");
        text.Should().NotContain("端口 80", "状态栏不出现中文诊断正文");
        detail.Should().Be("lifecycle.start.failed — nginx 启动失败：端口 80 已被占用",
            "完整正文不能丢，要留在详情里，并带上码方便检索");
    }

    [Fact]
    public void Describe_without_code_uses_stable_placeholder()
    {
        var error = new ErrorEnvelope { Message = "未知原因" };

        var (text, detail) = FailureText.Describe(UiStrings.ModuleStopFailed, error);

        text.Should().Contain(FailureText.NoCode);
        text.Should().NotContain("未知原因");
        detail.Should().Be("未知原因", "没有码时详情就是正文本身，不要再拼一遍 unknown");
    }

    [Fact]
    public void Describe_without_envelope_still_renders_prefix()
    {
        var (text, detail) = FailureText.Describe(UiStrings.ModuleStopFailed, null);

        text.Should().Be(
            string.Format(CultureInfo.CurrentCulture, UiStrings.ModuleStopFailed, FailureText.NoCode));
        detail.Should().BeNull("没有正文时详情必须是 null——空字符串会弹出空白提示框");
    }

    [Fact]
    public void DescribePlain_keeps_generic_text_and_puts_code_into_detail()
    {
        var error = new ErrorEnvelope { Code = new ErrorCode("site.hosts.denied"), Message = "无法写入 hosts" };

        var (text, detail) = FailureText.DescribePlain(UiStrings.SiteUpdateFailed, error);

        text.Should().Be(UiStrings.SiteUpdateFailed, "无占位符的通用语原样显示");
        detail.Should().Be("site.hosts.denied — 无法写入 hosts");
    }

    [Fact]
    public void FromException_uses_type_name_not_localized_message()
    {
        var exception = new InvalidOperationException("找不到已安装的 httpd");

        var (text, detail) = FailureText.FromException(UiStrings.ModuleStartFailed, exception);

        text.Should().Contain(nameof(InvalidOperationException), "异常没有错误码，用类型名当稳定的机器标识");
        text.Should().NotContain("找不到已安装的 httpd");
        detail.Should().Be("找不到已安装的 httpd");
    }

    [Fact]
    public void TextPlain_only_returns_status_text()
    {
        var error = new ErrorEnvelope { Code = new ErrorCode("site.hosts.denied"), Message = "端口被占用" };

        FailureText.TextPlain(UiStrings.SiteDeleteFailed, error).Should().Be(UiStrings.SiteDeleteFailed);
    }

    /// <summary>
    /// 回归闸：视图模型里不允许再把 <c>ErrorEnvelope.Message</c> 拼进状态栏。
    /// 单个调用点回退在界面上看不出来（中文正文只有非中文用户会察觉），
    /// 所以用源码扫描把「只允许 FailureText 读正文」钉死。
    /// </summary>
    [Fact]
    public void ViewModels_do_not_read_error_message_directly()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FlyEnv.slnx")))
            dir = dir.Parent;
        dir.Should().NotBeNull("找不到仓库根（FlyEnv.slnx）");

        var viewModels = Path.Combine(dir!.FullName, "src", "FlyEnv.Ui", "ViewModels");
        Directory.Exists(viewModels).Should().BeTrue(viewModels + " 不存在");

        // 只禁 ErrorEnvelope.Message（诊断正文）；计划器的 ErrorMessage 是"可直接展示的指引"，不算。
        // 三种写法都要覆盖：?./!./局部变量名——少一种，换个写法就能绕过闸门。
        string[] forbidden = ["Error?.Message", "Error!.Message", "error.Message", "envelope.Message"];
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(viewModels, "*.cs", SearchOption.AllDirectories))
        {
            // FailureText 是唯一允许读正文的地方（它负责把正文降级到详情/日志）。
            if (string.Equals(Path.GetFileName(file), "FailureText.cs", StringComparison.Ordinal))
                continue;

            // 判据是「读取正文的那一行必须在 FailureText 调用里」——
            // 只禁子串会把 FailureText.Describe(..., plan.ErrorMessage) 这种正解一起打死。
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                    continue; // 注释里提到这些成员是允许的
                // 调用可能跨行，所以判据看「本行 + 前两行」是否出现 FailureText。
                var window = string.Concat(lines[Math.Max(0, i - 2)..(i + 1)]);
                if (forbidden.Any(t => line.Contains(t, StringComparison.Ordinal))
                    && !window.Contains("FailureText", StringComparison.Ordinal))
                {
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
                }
            }
        }

        offenders.Should().BeEmpty(
            "状态栏只能显示本地化前缀 + 错误码；正文请走 FailureText.Describe/TextPlain（它会写日志）");
    }

    /// <summary>
    /// 回归闸②：连**异常的 Message**也不许直接进状态栏（审计 N-2 策略②的剩余 31 处）。
    /// <para>
    /// 与上面那条的区别：那条拦的是 <c>ErrorEnvelope.Message</c>（信封），这条拦的是
    /// <c>catch (Exception ex)</c> 之后把 <c>ex.Message</c> 拼进 UI 文案的写法。
    /// 例外只有两类，都必须显式写出来：原始 I/O 面板（终端/日志查看器）用 <c>// ui-raw</c> 标记，
    /// 以及 FailureText 自身（它负责把正文降级到详情与日志）。
    /// </para>
    /// </summary>
    [Fact]
    public void ViewModels_do_not_put_exception_message_into_ui_text()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FlyEnv.slnx")))
            dir = dir.Parent;
        dir.Should().NotBeNull("找不到仓库根（FlyEnv.slnx）");

        var viewModels = Path.Combine(dir!.FullName, "src", "FlyEnv.Ui", "ViewModels");
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(viewModels, "*.cs", SearchOption.AllDirectories))
        {
            if (string.Equals(Path.GetFileName(file), "FailureText.cs", StringComparison.Ordinal))
                continue;

            var lines = File.ReadAllLines(file);
            // catch 子句里声明的异常变量名（ex / exception / e …），逐行看它有没有被读 .Message。
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                foreach (Match m in CatchVariable.Matches(line))
                    names.Add(m.Groups[1].Value);
            }
            if (names.Count == 0)
                continue;

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                    continue;
                if (line.Contains("// ui-raw", StringComparison.Ordinal))
                    continue; // 原始 I/O 面板：正文必须原样给用户看

                var window = string.Concat(lines[Math.Max(0, i - 2)..(i + 1)]);
                if (window.Contains("FailureText", StringComparison.Ordinal)
                    || window.Contains("Serilog", StringComparison.Ordinal)
                    || window.Contains("Log.Warning", StringComparison.Ordinal))
                {
                    continue; // 正解：交给 FailureText（正文进日志）或直接写日志
                }

                if (names.Any(n => line.Contains(n + ".Message", StringComparison.Ordinal)))
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
            }
        }

        offenders.Should().BeEmpty(
            "异常正文不要拼进状态栏/提示文本；请用 FailureText.FromException（正文进详情与日志），"
            + "确实要给原文的原始 I/O 面板请标 `// ui-raw`");
    }

    // catch 子句里的异常变量：catch (Exception ex) / catch (IOException ex) when (...) / catch (Exception)
    private static readonly Regex CatchVariable =
        new(@"catch\s*\(\s*[A-Za-z_][\w.]*\s+([A-Za-z_]\w*)\s*[)]", RegexOptions.Compiled);
}
