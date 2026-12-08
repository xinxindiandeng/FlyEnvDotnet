using System.Text;

namespace FlyEnv.Infrastructure.Sites;

/// <summary>
/// nginx 主配置（conf/nginx.conf）中 vhost 目录 include 的幂等注入。
///
/// 存在理由（2026-12-03 对齐上游 FlyEnv 时确认）：官方 nginx Windows 包自带的 conf/nginx.conf
/// 里**没有**任何 vhost 目录 include，只有一个写死的 `server { listen 80; server_name localhost; }`。
/// 本项目 SiteCoordinator 把站点写到 {vhost}/nginx/{name}.conf，若主配置不 include 该目录，
/// 站点文件永远不生效——「创建成功、访问不到」。上游的做法是自带一份带
/// `include "#VHostPath#/*.conf";` 的模板整份覆盖；本项目不覆盖用户配置，改为**只注入那一行**。
///
/// 为什么不用正则扫全文：nginx 配置里 `{`/`}` 会出现在注释与引号字符串里
/// （如 `log_format` 的格式串），正则数不清层级。这里按字符扫描并跳过注释与引号内容。
///
/// 为什么还要「删除旧行」（2026-12-03 实测）：同一份 nginx 安装目录会跟着 runpath 走——
/// 先以 runpath A 启动过一次（注入了指向 A 的 include），换成 runpath B 后再启动，
/// 只判断「当前目录的 include 是否存在」就会在 B 上再追加一行，于是主配置里同时留下
/// 指向 A 与 B 的两行（实测 nginx.conf 出现重复 server_name、旧目录被删后 `nginx -t` 红）。
/// 因此注入前先把「指向别的目录、但形状与本项目写入完全一致」的旧行删掉，保证最多一行。
/// </summary>
public static class NginxBaseConfig
{
    // 本项目注入的 include 的固定形状：<runpath>/vhost/nginx/*.conf（见 SiteCoordinator / 两个组合根的 paths.Resolve("vhost")）。
    // 只删这个形状的行，用户自己 include 别的目录不会被误删。
    private const string VhostSubPath = "/vhost/nginx";
    private const string ConfWildcard = "/*.conf";
    private const string VhostIncludePattern = VhostSubPath + ConfWildcard;
    private const string IncludeKeyword = "include";

    /// <summary>注入结果。</summary>
    public enum Outcome
    {
        /// <summary>已注入（文本已改变）。</summary>
        Injected,

        /// <summary>删掉了指向其它运行目录的旧 include（并确保当前目录的那一行存在）。</summary>
        Replaced,

        /// <summary>已存在等价 include，未改动（幂等）。</summary>
        AlreadyPresent,

        /// <summary>配置里找不到 http 块，未改动（调用方应报错，而不是静默放过）。</summary>
        NoHttpBlock,
    }

    /// <summary>
    /// 确保 <paramref name="confText"/> 的 http 块内包含
    /// <c>include "&lt;vhostDir&gt;/*.conf";</c>，并清掉指向其它运行目录的同类旧 include。
    /// </summary>
    /// <param name="confText">conf/nginx.conf 全文。</param>
    /// <param name="vhostDir">vhost 目录（绝对路径；内部统一转正斜杠，nginx 两种都认）。</param>
    /// <returns>注入后的文本、结果分类，以及被删掉的旧目录（供调用方如实记日志）。</returns>
    public static (string Text, Outcome Result, IReadOnlyList<string> RemovedDirs) EnsureVhostInclude(
        string confText, string vhostDir)
    {
        ArgumentNullException.ThrowIfNull(confText);
        ArgumentException.ThrowIfNullOrWhiteSpace(vhostDir);

        var dir = NormalizeDir(vhostDir);
        var includeLine = $"include \"{dir}{ConfWildcard}\";";

        // 先收缩到「最多一行」：删掉指向别的运行目录的旧行。
        var (stripped, removed) = RemoveForeignVhostIncludes(confText, dir);

        // 幂等判据：同一目录的 include 已出现（允许用户手工加过、缩进/引号风格不同）。
        // 用「规范化后比较」而不是原文包含：用户可能写成单引号或多余空格。
        if (ContainsInclude(stripped, dir))
        {
            return removed.Count == 0
                ? (confText, Outcome.AlreadyPresent, removed)
                : (stripped, Outcome.Replaced, removed);
        }

        var httpOpen = FindHttpBlockOpen(stripped);
        if (httpOpen < 0)
            return (confText, Outcome.NoHttpBlock, Array.Empty<string>());

        var httpClose = FindMatchingClose(stripped, httpOpen);
        if (httpClose < 0)
            return (confText, Outcome.NoHttpBlock, Array.Empty<string>());

        // 插入到 http 块闭合花括号所在行的行首之前，缩进 4 空格（与块内其它指令一致）。
        var lineStart = stripped.LastIndexOf('\n', Math.Max(httpClose - 1, 0)) + 1;
        var indent = DetectIndent(stripped, httpOpen) + "    ";
        // 跟随文件既有换行风格：Windows 上用户用记事本改过就是 CRLF，混着写会让 diff 全行变动。
        var newline = stripped.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        var sb = new StringBuilder(stripped.Length + includeLine.Length + indent.Length + 2);
        sb.Append(stripped, 0, lineStart);
        sb.Append(indent).Append(includeLine).Append(newline);
        sb.Append(stripped, lineStart, stripped.Length - lineStart);
        return (sb.ToString(), removed.Count == 0 ? Outcome.Injected : Outcome.Replaced, removed);
    }

    private static string NormalizeDir(string dir)
        => dir.Replace('\\', '/').TrimEnd('/');

    /// <summary>
    /// 把「监听了本机绑不上的端口」的 server 块整段注释掉，返回新文本与被注释的端口。
    /// </summary>
    /// <param name="confText">conf/nginx.conf 全文。</param>
    /// <param name="unbindablePorts">本机无法 bind 的端口（调用方探测，通常是 80/443）。</param>
    /// <returns>处理后的文本、实际被注释掉的端口（去重、升序）。</returns>
    /// <remarks>
    /// 存在理由是一次 CI 实测（2026-12-08）：官方 Windows 包自带的 conf/nginx.conf 里有一个
    /// 写死的 <c>server { listen 80; }</c>。在 80 端口被 http.sys 或其它服务占着的机器上，
    /// nginx 启动即 <c>[emerg] bind() to 0.0.0.0:80 failed (10013)</c> 并退出 ——
    /// **用户站点一个都不工作，而用户自己的站点根本不在 80 上**。
    /// 官方包那个默认块只用来显示欢迎页，对我们没有价值；注释掉它，nginx 才能只为用户的站点服务。
    /// <code>
    /// 为什么不是「改端口」：改成 8080 之类同样可能被占，而且等于替用户新开了一个他没要的站点。
    /// 为什么不直接删：用户可能想恢复，注释掉可逆，且带一行说明。
    /// </code>
    /// <para>
    /// 幂等：注释后的内容对扫描器不可见，第二次调用不会再找到同一块；
    /// 一旦注释就**不再自动恢复**——端口反复被占/释放时来回改配置，比稳定更糟。
    /// </para>
    /// </remarks>
    public static (string Text, IReadOnlyList<int> DisabledPorts) NeutralizeUnbindableServers(
        string confText, IReadOnlyCollection<int> unbindablePorts)
    {
        ArgumentNullException.ThrowIfNull(confText);
        ArgumentNullException.ThrowIfNull(unbindablePorts);
        if (unbindablePorts.Count == 0)
            return (confText, Array.Empty<int>());

        var httpOpen = FindHttpBlockOpen(confText);
        if (httpOpen < 0)
            return (confText, Array.Empty<int>());
        var httpClose = FindMatchingClose(confText, httpOpen);
        if (httpClose < 0)
            return (confText, Array.Empty<int>());

        var blocks = FindChildBlocks(confText, httpOpen, httpClose, "server");
        var disabled = new List<int>();
        var result = confText;
        // 从后往前替换：前一处改动不会让后面的偏移失效。
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            var (start, end) = blocks[i];
            var blockText = result[start..end];
            var hit = ListenPorts(blockText).Where(unbindablePorts.Contains).Distinct().Order().ToList();
            if (hit.Count == 0)
                continue;

            var replacement = CommentBlock(blockText, hit);
            result = string.Concat(result.AsSpan(0, start), replacement, result.AsSpan(end));
            disabled.AddRange(hit);
        }

        disabled.Sort();
        return (result, disabled);
    }

    // 整段注释：每行前面加 "# "，行首再插一行「为什么」——没有理由的自动改动等于给用户埋雷。
    private static string CommentBlock(string blockText, IReadOnlyList<int> ports)
    {
        var newline = blockText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var sb = new StringBuilder(blockText.Length + 200);
        sb.Append("# [FlyEnv] 下面这个 server 块监听端口 ")
            .Append(string.Join('/', ports))
            .Append("，而本机这个端口绑不上（http.sys 或其它服务占用）。").Append(newline);
        sb.Append("# 留着它 nginx 会整体起不来（[emerg] bind() failed 10013），用户站点也一起不可用；").Append(newline);
        sb.Append("# 需要时手动取消注释即可。").Append(newline);

        foreach (var line in blockText.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            sb.Append(text.Length == 0 ? "#" : "# " + text).Append(newline);
        }
        return sb.ToString();
    }

    // 找 http 块里的直接子块（如 server），返回 [行首, 块尾之后) 的区间。
    private static List<(int Start, int End)> FindChildBlocks(string text, int blockOpen, int blockClose, string keyword)
    {
        var found = new List<(int, int)>();
        var depth = 0;
        var i = blockOpen;
        while (i < blockClose)
        {
            var c = text[i];
            if (c == '#')
            {
                i = SkipLine(text, i);
                continue;
            }
            if (c is '"' or '\'')
            {
                i = SkipQuoted(text, i);
                continue;
            }
            if (c == '{')
            {
                depth++;
                i++;
                continue;
            }
            if (c == '}')
            {
                depth--;
                i++;
                continue;
            }

            if (depth == 1
                && IsWordStart(text, i)
                && text.AsSpan(i).StartsWith(keyword, StringComparison.OrdinalIgnoreCase)
                && !IsWordChar(text, i + keyword.Length))
            {
                var j = i + keyword.Length;
                while (j < text.Length && char.IsWhiteSpace(text[j]))
                    j++;
                if (j < text.Length && text[j] == '{')
                {
                    var close = FindMatchingClose(text, j);
                    if (close < 0 || close > blockClose)
                        break;
                    var lineStart = text.LastIndexOf('\n', Math.Max(i - 1, 0)) + 1;
                    found.Add((lineStart, close + 1));
                    i = close + 1;
                    continue;
                }
            }
            i++;
        }
        return found;
    }

    // 取出块内所有生效的 listen 端口（跳过注释；`listen 80;` / `listen *:80;` / `listen 0.0.0.0:443 ssl;` 都算）。
    private static IEnumerable<int> ListenPorts(string blockText)
    {
        foreach (var raw in blockText.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("listen", StringComparison.OrdinalIgnoreCase))
                continue;
            if (line.Length > 6 && IsWordChar(line, 6))
                continue; // listenxxx
            var hash = line.IndexOf('#');
            if (hash >= 0)
                line = line[..hash].Trim();
            var rest = line[6..].Trim();
            var stop = rest.IndexOfAny([';', ' ', '\t']);
            var token = stop < 0 ? rest : rest[..stop];
            if (token.Length == 0)
                continue;
            if (token.StartsWith("unix:", StringComparison.OrdinalIgnoreCase))
                continue;
            var colon = token.LastIndexOf(':');
            var portText = colon >= 0 ? token[(colon + 1)..] : token;
            if (int.TryParse(portText, out var port))
                yield return port;
        }
    }

    /// <summary>
    /// 删掉指向「其它」vhost 目录、且形状为 <c>&lt;...&gt;/vhost/nginx/*.conf</c> 的 include 行。
    /// 行尾换行符原样保留（配置文件可能是 CRLF），不改动其它任何一行。
    /// </summary>
    private static (string Text, IReadOnlyList<string> RemovedDirs) RemoveForeignVhostIncludes(
        string confText, string normalizedDir)
    {
        List<string>? removed = null;
        var sb = new StringBuilder(confText.Length);
        var pos = 0;
        while (pos < confText.Length)
        {
            var nl = confText.IndexOf('\n', pos);
            var end = nl < 0 ? confText.Length : nl + 1;
            var line = confText[pos..end];
            if (TryGetVhostIncludeDir(line, out var target)
                && !string.Equals(target, normalizedDir, StringComparison.OrdinalIgnoreCase))
            {
                (removed ??= []).Add(target);
            }
            else
            {
                sb.Append(line);
            }
            pos = end;
        }

        return removed is null ? (confText, Array.Empty<string>()) : (sb.ToString(), removed);
    }

    /// <summary>
    /// 若 <paramref name="line"/> 是一条指向本项目 vhost 目录的 include 指令，
    /// 取出其中的目录部分（已规范化：正斜杠、无尾斜杠）。
    /// </summary>
    private static bool TryGetVhostIncludeDir(string line, out string dir)
    {
        dir = string.Empty;
        var text = line.Trim();
        if (!text.StartsWith(IncludeKeyword, StringComparison.OrdinalIgnoreCase))
            return false;
        // include_once / includes 之类不是同一条指令。
        if (text.Length > IncludeKeyword.Length && IsWordChar(text, IncludeKeyword.Length))
            return false;

        var rest = text[IncludeKeyword.Length..].TrimStart();
        string pattern;
        if (rest.Length > 0 && (rest[0] == '"' || rest[0] == '\''))
        {
            var close = rest.IndexOf(rest[0], 1);
            if (close < 0)
                return false;
            pattern = rest[1..close];
        }
        else
        {
            // 引号可以省略（nginx 允许），取到分号/空白/注释为止。
            var stop = rest.IndexOfAny([';', '#', ' ', '\t']);
            pattern = stop < 0 ? rest : rest[..stop];
        }

        pattern = NormalizeDir(pattern);
        // 形状必须与本项目写入的一致；`}` 开头的行、用户自定义目录都不动。
        if (!pattern.EndsWith(VhostIncludePattern, StringComparison.OrdinalIgnoreCase))
            return false;

        dir = pattern[..^ConfWildcard.Length];
        return true;
    }

    // 已存在等价 include（单/双引号、任意空白、正反斜杠都算）。
    private static bool ContainsInclude(string confText, string normalizedDir)
    {
        foreach (var raw in confText.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(IncludeKeyword, StringComparison.OrdinalIgnoreCase))
                continue;
            // include_once / includes 不是同一条指令（与 TryGetVhostIncludeDir 同判据，避免误判为"已存在"）。
            if (line.Length > IncludeKeyword.Length && IsWordChar(line, IncludeKeyword.Length))
                continue;
            // 去注释：include 行里出现 # 之后的都是注释。
            var hash = line.IndexOf('#');
            if (hash >= 0)
                line = line[..hash].Trim();
            if (!line.Contains(ConfWildcard, StringComparison.OrdinalIgnoreCase))
                continue;
            var candidate = line.Replace("'", "\"").Replace('\\', '/');
            if (candidate.Contains(normalizedDir + ConfWildcard, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // 找 http 块开括号位置（跳过注释与引号）。
    private static int FindHttpBlockOpen(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            // 注释：跳到行尾。
            if (text[i] == '#')
            {
                i = SkipLine(text, i);
                continue;
            }

            if (IsWordStart(text, i)
                && text.AsSpan(i).StartsWith("http", StringComparison.OrdinalIgnoreCase)
                && !IsWordChar(text, i + 4))
            {
                var j = i + 4;
                while (j < text.Length && char.IsWhiteSpace(text[j]))
                    j++;
                if (j < text.Length && text[j] == '{')
                    return j;
                // 不是块（如 http2 / 变量名）：继续往后扫。
            }

            i++;
        }
        return -1;
    }

    // 从开括号位置找到配对的闭括号（跳过注释与引号内容）。
    private static int FindMatchingClose(string text, int openIndex)
    {
        var depth = 0;
        var i = openIndex;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '#')
            {
                i = SkipLine(text, i);
                continue;
            }
            if (c is '"' or '\'')
            {
                i = SkipQuoted(text, i);
                continue;
            }
            if (c == '{')
                depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return i;
            }
            i++;
        }
        return -1;
    }

    private static int SkipLine(string text, int index)
    {
        var nl = text.IndexOf('\n', index);
        return nl < 0 ? text.Length : nl;
    }

    private static int SkipQuoted(string text, int index)
    {
        var quote = text[index];
        var i = index + 1;
        while (i < text.Length)
        {
            if (text[i] == '\\')
            {
                i += 2;
                continue;
            }
            if (text[i] == quote)
                return i + 1;
            i++;
        }
        return text.Length;
    }

    private static bool IsWordChar(string text, int index)
        => index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_');

    private static bool IsWordStart(string text, int index)
        => index == 0 || !IsWordChar(text, index - 1);

    // 取 http 所在行的前导空白，作为块内指令缩进基准。
    private static string DetectIndent(string text, int httpOpen)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(httpOpen - 1, 0)) + 1;
        var i = lineStart;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
            i++;
        return text[lineStart..i];
    }
}
