using FlyEnv.Infrastructure.Sites;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// nginx 主配置 vhost include 注入契约测试。
///
/// 重点锁住 2026-12-03 实测到的真实缺陷：换 runpath 后主配置里留下**两行** include
/// （旧运行目录 + 新运行目录），nginx 会同时加载两边站点（重复 server_name），
/// 旧目录被删后 `nginx -t` 直接红。修法是注入前删掉指向别的目录的旧行。
///
/// 会红的证明（别只信绿）：把 NginxBaseConfig.RemoveForeignVhostIncludes 开头的清理逻辑
/// 临时改成 `return (confText, Array.Empty&lt;string&gt;());`（即旧行为：只追加、不清理），
/// 本文件 10 条里恰有 3 条转红——「换运行目录」「新旧两行并存」「CRLF」。
/// 若哪天这 3 条在旧行为下仍然绿，说明断言已经照不到缺陷，必须重写。
/// </summary>
public sealed class NginxBaseConfigTests
{
    // http 块里的空闲位置：往这里插行，避免用 Replace 猜缩进。
    private const string Base = """
        worker_processes  1;

        http {
            include       mime.types;
            default_type  application/octet-stream;

            server {
                listen       80;
                server_name  localhost;
                location / {
                    root   html;
                    index  index.html;
                }
            }
        }
        """;

    private const string Anchor = "    default_type  application/octet-stream;\n";

    private static string WithLines(params string[] lines)
        => Base.Replace(Anchor, Anchor + string.Concat(lines.Select(l => l + "\n")), StringComparison.Ordinal);

    [Fact(DisplayName = "注入：http 块内追加一行 include，位置在 http 闭合花括号之前")]
    public void EnsureVhostInclude_InjectsLineBeforeHttpClose()
    {
        var (text, outcome, removed) = NginxBaseConfig.EnsureVhostInclude(Base, @"C:\run\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.Injected);
        removed.Should().BeEmpty();
        text.Should().Contain("include \"C:/run/vhost/nginx/*.conf\";");
        text.IndexOf("include \"C:/run/vhost/nginx/*.conf\";", StringComparison.Ordinal)
            .Should().BeLessThan(text.LastIndexOf('}'));
    }

    [Fact(DisplayName = "幂等：同目录已有 include → 文本一字不改")]
    public void EnsureVhostInclude_SameDir_IsIdempotent()
    {
        var (first, _, _) = NginxBaseConfig.EnsureVhostInclude(Base, @"C:\run\vhost\nginx");
        var (second, outcome, removed) = NginxBaseConfig.EnsureVhostInclude(first, @"C:\run\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.AlreadyPresent);
        removed.Should().BeEmpty();
        second.Should().Be(first);
    }

    [Fact(DisplayName = "幂等：用户手写单引号 + 反斜杠也算已存在")]
    public void EnsureVhostInclude_UserStyleVariant_IsAlreadyPresent()
    {
        var conf = WithLines("    include 'C:\\run\\vhost\\nginx/*.conf';");

        var (text, outcome, _) = NginxBaseConfig.EnsureVhostInclude(conf, @"C:\run\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.AlreadyPresent);
        text.Should().Be(conf);
    }

    [Fact(DisplayName = "换运行目录：删掉旧目录 include，只留新目录一行")]
    public void EnsureVhostInclude_AfterRunpathChange_ReplacesOldLine()
    {
        var (oldInject, _, _) = NginxBaseConfig.EnsureVhostInclude(Base, @"G:\学习demo\out\e2e\vhost\nginx");

        var (text, outcome, removed) = NginxBaseConfig.EnsureVhostInclude(oldInject, @"C:\flyenv-e2e\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.Replaced);
        removed.Should().ContainSingle().Which.Should().Be("G:/学习demo/out/e2e/vhost/nginx");
        text.Should().Contain("include \"C:/flyenv-e2e/vhost/nginx/*.conf\";");
        // 关键断言：旧行必须彻底消失（这正是实测缺陷）。
        text.Should().NotContain("out/e2e/vhost/nginx/*.conf");
        CountOf(text, "vhost/nginx/*.conf").Should().Be(1);
    }

    [Fact(DisplayName = "缺陷现场：新旧两行并存时也要收敛成一行")]
    public void EnsureVhostInclude_NewDirPresentButOldLineLingers_StillRemovesOld()
    {
        // 实测 nginx.conf 第 117-118 行的真实形状。
        var conf = WithLines(
            "    include \"G:/old/vhost/nginx/*.conf\";",
            "    include \"C:/new/vhost/nginx/*.conf\";");

        var (text, outcome, removed) = NginxBaseConfig.EnsureVhostInclude(conf, @"C:\new\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.Replaced);
        removed.Should().ContainSingle().Which.Should().Be("G:/old/vhost/nginx");
        text.Should().NotContain("G:/old/vhost/nginx");
        CountOf(text, "vhost/nginx/*.conf").Should().Be(1);
    }

    [Fact(DisplayName = "范围隔离：用户自己的 include 不会被误删")]
    public void EnsureVhostInclude_KeepsUserOwnedIncludes()
    {
        var conf = WithLines(
            "    include \"D:/my-sites/*.conf\";",
            "    include \"D:/other/vhost/apache/*.conf\";");

        var (text, outcome, removed) = NginxBaseConfig.EnsureVhostInclude(conf, @"C:\run\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.Injected);
        removed.Should().BeEmpty();
        text.Should().Contain("include \"D:/my-sites/*.conf\";");
        text.Should().Contain("include \"D:/other/vhost/apache/*.conf\";");
    }

    [Fact(DisplayName = "CRLF 配置：删旧行 + 新行也用 CRLF，不引入混合换行")]
    public void EnsureVhostInclude_CrlfInput_KeepsLineEndings()
    {
        var crlfBase = Base.Replace("\n", "\r\n", StringComparison.Ordinal);
        var conf = crlfBase.Replace(
            Anchor.Replace("\n", "\r\n", StringComparison.Ordinal),
            Anchor.Replace("\n", "\r\n", StringComparison.Ordinal)
                + "    include \"G:/old/vhost/nginx/*.conf\";\r\n",
            StringComparison.Ordinal);

        var (text, outcome, _) = NginxBaseConfig.EnsureVhostInclude(conf, @"C:\run\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.Replaced);
        text.Should().NotContain("G:/old/vhost/nginx");
        CountOf(text, "\r\n").Should().Be(CountOf(text, "\n")); // 每个 LF 都有 CR
    }

    [Fact(DisplayName = "找不到 http 块：如实返回 NoHttpBlock 且不改文本")]
    public void EnsureVhostInclude_NoHttpBlock_ReportsFailure()
    {
        var conf = "events { worker_connections 1024; }\n";

        var (text, outcome, removed) = NginxBaseConfig.EnsureVhostInclude(conf, @"C:\run\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.NoHttpBlock);
        removed.Should().BeEmpty();
        text.Should().Be(conf);
    }

    [Fact(DisplayName = "注释掉的 include：不算已存在，也不会被当成旧行删掉")]
    public void EnsureVhostInclude_CommentedInclude_IsIgnored()
    {
        var conf = WithLines("    # include \"C:/run/vhost/nginx/*.conf\";");

        var (text, outcome, _) = NginxBaseConfig.EnsureVhostInclude(conf, @"C:\run\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.Injected);
        text.Should().Contain("# include \"C:/run/vhost/nginx/*.conf\";");
        CountOf(text, "vhost/nginx/*.conf").Should().Be(2); // 注释 1 处 + 新增 1 处
    }

    [Fact(DisplayName = "include_once 不是同一条指令：既不算已存在，也不会被删")]
    public void EnsureVhostInclude_IncludeOnce_IsNotTreatedAsOurs()
    {
        // 指向当前目录的 include_once 不能被当成"已存在"，否则站点永远不会生效。
        var conf = WithLines("    include_once \"C:/run/vhost/nginx/*.conf\";");

        var (text, outcome, removed) = NginxBaseConfig.EnsureVhostInclude(conf, @"C:\run\vhost\nginx");

        outcome.Should().Be(NginxBaseConfig.Outcome.Injected);
        removed.Should().BeEmpty();
        text.Should().Contain("include_once \"C:/run/vhost/nginx/*.conf\";");
        CountOf(text, "vhost/nginx/*.conf").Should().Be(2); // include_once 保留 + 新增真 include
    }

    [Fact(DisplayName = "默认 server 监听绑不上的 80 → 整段注释，并报出被注释的端口")]
    public void NeutralizeUnbindableServers_PortUnbindable_CommentsWholeBlock()
    {
        var (text, disabled) = NginxBaseConfig.NeutralizeUnbindableServers(Base, [80]);

        disabled.Should().Equal(80);
        ActiveListenLines(text).Should().BeEmpty("生效的 listen 80 必须消失，否则 nginx 仍然起不来");
        text.Should().Contain("# [FlyEnv] 下面这个 server 块监听端口 80", "自动改动必须写清理由");
        // 整段注释（含嵌套块）：只注释 listen 一行会留下没有 listen 的 server 块，nginx 仍按 80 处理。
        text.Split('\n').Where(IsCommentedLine).Should().Contain(
            line => line.Contains("location / {", StringComparison.Ordinal));
        text.Split('\n').Where(IsCommentedLine).Should().Contain(
            line => line.Contains("listen       80;", StringComparison.Ordinal));
        CountOf(text, "{").Should().Be(CountOf(text, "}"), "注释不能破坏花括号配对，否则 nginx -t 直接红");
        text.Should().Contain("worker_processes  1;", "块外内容一律不动");
    }

    [Fact(DisplayName = "默认 server 的端口能绑 → 一个字都不改")]
    public void NeutralizeUnbindableServers_NothingUnbindable_LeavesTextAlone()
    {
        var (text, disabled) = NginxBaseConfig.NeutralizeUnbindableServers(Base, []);

        disabled.Should().BeEmpty();
        text.Should().Be(Base);
    }

    [Fact(DisplayName = "只注释绑不上的那个端口，用户自己的 8080 站点不受牵连")]
    public void NeutralizeUnbindableServers_OtherPortsUntouched()
    {
        var conf = WithLines("""
                server {
                    listen       8080;
                    server_name  mysite.test;
                }
            """);

        var (text, disabled) = NginxBaseConfig.NeutralizeUnbindableServers(conf, [80]);

        disabled.Should().Equal(80);
        ActiveListenLines(text).Should().ContainSingle().Which.Should().Contain("8080");
    }

    [Fact(DisplayName = "幂等：注释过之后再跑一次不再改动（也不会自动恢复）")]
    public void NeutralizeUnbindableServers_RunTwice_IsIdempotent()
    {
        var (once, _) = NginxBaseConfig.NeutralizeUnbindableServers(Base, [80]);
        var (twice, again) = NginxBaseConfig.NeutralizeUnbindableServers(once, [80]);

        again.Should().BeEmpty("第二次不该再找到同一个 server 块");
        twice.Should().Be(once);
    }

    [Fact(DisplayName = "没有 http 块 → 原样返回（不猜结构）")]
    public void NeutralizeUnbindableServers_NoHttpBlock_ReturnsUnchanged()
    {
        const string conf = "worker_processes 1;\n";

        var (text, disabled) = NginxBaseConfig.NeutralizeUnbindableServers(conf, [80]);

        disabled.Should().BeEmpty();
        text.Should().Be(conf);
    }

    // 生效（未被注释）的 listen 行。
    private static List<string> ActiveListenLines(string confText)
        => confText.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("listen", StringComparison.OrdinalIgnoreCase))
            .ToList();

    // 注释行：# 前面允许有缩进（块内内容带原缩进）。
    private static bool IsCommentedLine(string line) => line.TrimStart().StartsWith('#');

    private static int CountOf(string haystack, string needle)
    {
        var count = 0;
        var idx = 0;
        while ((idx = haystack.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += needle.Length;
        }
        return count;
    }
}
