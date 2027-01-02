using System.IO;
using System.IO.Enumeration;

namespace FlyEnv.Application.Lifecycle;

/// <summary>
/// binLayout 路径渲染助手（开发文档 M 层）。
/// binLayout 是**候选列表**：按顺序取第一个真实存在的入口。
/// 为什么是列表而不是单值：同一个发布物在不同打包者手里布局不同（Apache Windows 是
/// <c>Apache24/bin/httpd.exe</c>，Linux 是 <c>bin/httpd</c>；PHP FPM 有的包是
/// <c>sbin/php-fpm</c>，有的直接在根）。写成单值意味着每遇到一种布局就要改一次档案，
/// 而商店全量遍历一次就能撞见好几种。
/// </summary>
/// <remarks>
/// 公开（而非 internal）的理由：宿主层要「在启动之前」回答"这个模块的可执行文件在哪"——
/// CLI 的 <c>privilege status/grant</c> 要给 <c>setcap</c> 的目标路径，
/// 商店全量遍历要判特权端口。这些调用都发生在 <c>LifecycleCoordinator</c> 之外，
/// 若各自复制一遍 <c>{root}</c> 渲染规则，分隔符统一那个坑（见 <see cref="Render"/>）
/// 迟早会在某个复制品里丢掉。
/// </remarks>
public static class ServiceBinPath
{
    /// <summary>
    /// 渲染 binLayout 的第一条（不检查存在性）；空列表返回 null。
    /// 仅用于"期望路径"的错误文案；启动/特权判定请用 <see cref="RenderExisting"/>。
    /// </summary>
    /// <remarks>
    /// 渲染后统一分隔符：档案里写的是 <c>{root}/php-cgi.exe</c>（正斜杠，跨平台书写友好），
    /// 替换后就成了 <c>C:\...\1.0.0/php-cgi.exe</c> 这种混合分隔符。进程启动能容忍，
    /// 但 shim 是 <c>.cmd</c> 脚本——cmd.exe 对正斜杠的解析历来是坑（某些位置会被当开关），
    /// 而且日志/报错里混着两种分隔符也很难排查。所以在 Windows 上统一成正斜杠以外的本机分隔符。
    /// 只做「/ → 本机分隔符」单向转换：Unix 上文件名里的反斜杠是合法字符，不能反向替换。
    /// </remarks>
    public static string? Render(string installRoot, IReadOnlyList<string> binLayout)
        => binLayout.Count == 0 ? null : RenderSingle(installRoot, binLayout[0]);

    /// <summary>渲染单条布局（支持 {root} 与通配符 * / ?；通配符原样保留）。</summary>
    public static string? RenderSingle(string installRoot, string? layout)
    {
        if (string.IsNullOrWhiteSpace(layout))
            return null;
        var rendered = layout.Replace("{root}", installRoot, StringComparison.OrdinalIgnoreCase);
        return Path.DirectorySeparatorChar == '/'
            ? rendered
            : rendered.Replace('/', Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// 按 binLayout 顺序找到第一个**真实存在**的可执行文件；都找不到返回 null。
    /// 条目可含通配符（如 <c>{root}/mkcert*.exe</c>、<c>{root}/*/bin/ruby.exe</c>），
    /// 用于发布物文件名带版本/平台后缀、无法在档案里写死的情况。
    /// </summary>
    public static string? RenderExisting(string installRoot, IReadOnlyList<string> binLayout)
    {
        foreach (var layout in binLayout)
        {
            var rendered = RenderSingle(installRoot, layout);
            if (string.IsNullOrWhiteSpace(rendered))
                continue;

            if (rendered.IndexOf('*') < 0 && rendered.IndexOf('?') < 0)
            {
                if (File.Exists(rendered))
                    return rendered;
                continue;
            }

            var match = FindWildcard(installRoot, layout!);
            if (match is not null)
                return match;
        }
        return null;
    }

    /// <summary>
    /// 把 binLayout 渲染成一句"期望路径"（多条用 <c> | </c> 分隔），用于可执行文件缺失的报错。
    /// </summary>
    public static string DescribeExpected(string installRoot, IReadOnlyList<string> binLayout)
    {
        if (binLayout.Count == 0)
            return "(档案未声明 binLayout)";
        var parts = new string[binLayout.Count];
        for (var i = 0; i < binLayout.Count; i++)
            parts[i] = RenderSingle(installRoot, binLayout[i]) ?? binLayout[i];
        return string.Join(" | ", parts);
    }

    // 通配符匹配：枚举安装根下所有文件，用 FileSystemName 的 simple expression 规则比较相对路径。
    // * 可以跨目录分隔符（这是 .NET 的实现语义），因此 "*/bin/ruby.exe" 能命中
    // "ruby-3.4.7-x64/bin/ruby.exe"，不需要为每一层目录写一个 *。
    private static string? FindWildcard(string installRoot, string layout)
    {
        if (!Directory.Exists(installRoot))
            return null;

        var pattern = RenderSingle(installRoot, layout) ?? layout;
        pattern = pattern.Replace('\\', '/');
        var root = Path.GetFullPath(installRoot).Replace('\\', '/').TrimEnd('/');
        if (pattern.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            pattern = pattern[root.Length..].TrimStart('/');
        else
            return null;

        string? best = null;
        try
        {
            foreach (var file in Directory.EnumerateFiles(installRoot, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(installRoot, file).Replace('\\', '/');
                if (!FileSystemName.MatchesSimpleExpression(pattern, rel, ignoreCase: true))
                    continue;
                // 只留字典序最小的一个：早先是「全部装进 List → Sort → 取 [0]」，
                // 在 node_modules 那种几万文件的安装树里，匹配项多时白占一份字符串数组。
                if (best is null || string.Compare(file, best, StringComparison.OrdinalIgnoreCase) < 0)
                    best = file;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return best;
    }

    /// <summary>
    /// 渲染启动参数：逐项替换 {root} 占位符（可空 → 空数组）。
    /// 逐项替换而非拼成一条命令行：参数边界由 ArgumentList 保证，含空格的安装路径不会被拆开。
    /// </summary>
    public static IReadOnlyList<string> RenderArguments(string installRoot, IReadOnlyList<string>? startArguments)
    {
        if (startArguments is null || startArguments.Count == 0)
            return Array.Empty<string>();

        var rendered = new string[startArguments.Count];
        for (var i = 0; i < startArguments.Count; i++)
            rendered[i] = startArguments[i].Replace("{root}", installRoot, StringComparison.OrdinalIgnoreCase);
        return rendered;
    }

    /// <summary>
    /// 描述安装目录的实际布局（相对路径，目录带尾斜杠），用于「可执行文件不存在」时的诊断。
    /// </summary>
    /// <param name="installRoot">安装根目录。</param>
    /// <param name="maxEntries">最多列出多少条（防止巨型包把日志冲爆）。</param>
    /// <param name="maxDepth">向下展开的层数。</param>
    /// <returns>逗号分隔的相对路径；目录为空或不存在时返回提示语。</returns>
    /// <remarks>
    /// 存在的理由很具体：包内布局与档案的 <c>binLayout</c> 不一致时，原来的报错只有
    /// <c>Process.Start</c> 抛的 "The system cannot find the file specified"——
    /// 既没说缺的是哪个文件，也没说实际有什么。商店全量遍历一跑就是几十条这种报错，
    /// 每条都要重新下载几十 MB 的包才能查明布局，成本高到不可接受。
    /// 把实际布局写进错误，报告本身就成了修复依据。
    /// </remarks>
    public static string DescribeLayout(string installRoot, int maxEntries = 24, int maxDepth = 2)
    {
        if (string.IsNullOrWhiteSpace(installRoot) || !Directory.Exists(installRoot))
            return "(安装目录不存在)";

        var items = new List<string>();
        Collect(installRoot, installRoot, 0, maxDepth, maxEntries, items);
        if (items.Count == 0)
            return "(安装目录为空)";
        return string.Join(", ", items);
    }

    private static void Collect(string root, string dir, int depth, int maxDepth, int maxEntries, List<string> items)
    {
        if (depth >= maxDepth || items.Count >= maxEntries)
            return;

        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // 读不到就跳过这一层，诊断信息不完整好过抛异常
        }

        Array.Sort(entries, StringComparer.OrdinalIgnoreCase);
        foreach (var path in entries)
        {
            if (items.Count >= maxEntries)
            {
                items.Add("…");
                return;
            }

            var rel = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
            if (Directory.Exists(path))
            {
                items.Add(rel + "/");
                Collect(root, path, depth + 1, maxDepth, maxEntries, items);
            }
            else
            {
                items.Add(rel);
            }
        }
    }
}
