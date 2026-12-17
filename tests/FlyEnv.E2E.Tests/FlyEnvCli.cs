using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FlyEnv.E2ETests;

/// <summary>一次 CLI 调用的结果（含命令行，便于失败时自证）。</summary>
/// <param name="Command">实际执行的命令行。</param>
/// <param name="ExitCode">退出码。</param>
/// <param name="StdOut">标准输出。</param>
/// <param name="StdErr">标准错误。</param>
public sealed record CliResult(string Command, int ExitCode, string StdOut, string StdErr)
{
    /// <summary>合并输出（判断"到底发生了什么"时按顺序看两股流）。</summary>
    public string All => StdOut + Environment.NewLine + StdErr;

    /// <summary>
    /// 压掉 <c>\r</c> 覆盖式刷新的中间态，只保留每行最后一次写下的内容。
    /// </summary>
    /// <remarks>
    /// 为什么必须做：进度条用 <c>\r</c> 反复覆盖同一行，被捕获下来却是几百段拼接。
    /// 而失败输出会被塞进异常消息与 CI 注解（都有长度上限），于是"真正的错误"
    /// 被一串同值的百分比挤到截断点之外——实测一次 e2e 失败，注解里 3000 字符
    /// 全是 "0%"，错误正文一个字都没有，等于红了也查不出原因。
    /// </remarks>
    /// <param name="text">原始输出。</param>
    /// <returns>每行只保留最后一段的文本。</returns>
    public static string Squeeze(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('\r', StringComparison.Ordinal) < 0)
            return text;

        // 逐行重建，而不是"每行补一个 \n"：那样会给末尾多添一个换行，
        // 而调用方拿这个字符串做断言（Equals）时会被这个看不见的差异绊一下。
        var lines = text.Split('\n');
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                builder.Append('\n');

            // 先剥掉行尾的 \r：那是 CRLF 的换行符，不是"覆盖刷新"。
            // 少了这一步，"abc\r\n" 会被当成"最后一段是空"而整行消失——
            // 而 All 用的就是 Environment.NewLine（Windows 上是 CRLF），
            // 于是每一条输出都会被吃掉。这条 bug 是被本类自己的测试当场抓住的。
            var line = lines[i].TrimEnd('\r');
            var at = line.LastIndexOf('\r');
            builder.Append(at >= 0 ? line[(at + 1)..] : line);
        }
        return builder.ToString();
    }

    /// <summary>
    /// 退出码非 0 时抛异常，异常消息里带命令行 + 两股输出。
    /// </summary>
    /// <remarks>
    /// 为什么把输出塞进异常消息：CI 上失败只会看到断言消息，看不到进程输出。
    /// 只写"安装失败"这种话，等于让人去重跑一遍才能知道原因——而重跑要再下几百 MB。
    /// </remarks>
    /// <param name="what">正在做的事（人类可读）。</param>
    /// <param name="diagnosis">失败时追加的旁证（只在失败分支才会被调用方算出；成功时为 null）。</param>
    /// <returns>自身（成功时）。</returns>
    public CliResult EnsureSuccess(string what, string? diagnosis = null)
    {
        if (ExitCode == 0)
            return this;
        var extra = string.IsNullOrWhiteSpace(diagnosis) ? string.Empty : Environment.NewLine + diagnosis;
        throw new InvalidOperationException(
            string.Create(CultureInfo.InvariantCulture,
                $"{what} 失败：exit={ExitCode}{Environment.NewLine}命令：{Command}{Environment.NewLine}输出：{Clip(Squeeze(All))}{extra}"));
    }

    /// <summary>截断过长输出（CI 注解与日志都不喜欢几 MB 的错误消息）。</summary>
    /// <param name="text">原始文本。</param>
    /// <param name="limit">保留字符数。</param>
    /// <returns>截断后的文本。</returns>
    public static string Clip(string text, int limit = 3000)
        => text.Length <= limit ? text : text[..limit] + " …（已截断）";
}

/// <summary>
/// 以**黑盒**方式驱动 <c>flyenv.exe</c>：E2E 只碰命令行与外部可观测事实（HTTP/SQL/文件）。
/// </summary>
/// <remarks>
/// 为什么不在测试里引用产品程序集直接调 <c>SiteCoordinator</c>：那会把"装配是否漂移"
/// 这件事从被测范围里拿掉——真实故障恰恰常出在装配（少了某个 StartPreparer、
/// Profiles 没复制到输出目录、vhost 根算错）。而 CLI 是唯一的装配点，跑它就等于跑用户那条路。
/// </remarks>
internal static class FlyEnvCli
{
    private const string CliPathVariable = "FLYENV_CLI_PATH";

    private static readonly Lazy<string> ExeLazy = new(ResolveExe, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Regex VersionLine = new(@"^\s+(\d[\w.\-]*)\s", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>CLI 可执行文件绝对路径。</summary>
    public static string ExePath => ExeLazy.Value;

    /// <summary>跑一条 CLI 命令（自动追加 <c>-r &lt;runpath&gt;</c>）。</summary>
    /// <param name="runPath">运行目录（隔离用，每个场景一个）。</param>
    /// <param name="timeout">超时（下载类给足）。</param>
    /// <param name="args">命令与参数。</param>
    /// <returns>调用结果（不校验退出码）。</returns>
    public static async Task<CliResult> RunAsync(string runPath, TimeSpan timeout, params string[] args)
    {
        var psi = new ProcessStartInfo(ExePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // CLI 打印中文，但断言只认 ASCII 片段（版本号/端口/状态码）。
            // 钉成 UTF-8 而不是跟随控制台代码页：中文乱码也不影响那些片段的判读。
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = Directory.Exists(runPath) ? runPath : Path.GetTempPath(),
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add("-r");
        psi.ArgumentList.Add(runPath);
        // 下载目录全场景共用：压缩包同版本只下一遍（mysql 单包 ~250MB，5 个场景各下一遍纯属浪费）。
        // 运行目录仍然各自独立，隔离性不受影响。
        psi.ArgumentList.Add("--downloads");
        psi.ArgumentList.Add(E2eEnvironment.SharedDownloadsDir);

        var command = ExePath + " " + string.Join(' ', psi.ArgumentList);
        E2eEnvironment.RecordProgress(command);

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var cts = new CancellationTokenSource(timeout);
        var exited = true;
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            exited = false;
            Kill(process);
        }

        // **必须给读取加宽限**：CLI 启动的服务进程若继承了 stdout 的管道写端，
        // 那么即使 CLI 已退出，ReadToEnd 也永远等不到 EOF。
        // 实测代价：整组用例卡到 job 90 分钟上限被取消，期间一条日志都没有。
        // 这里的取舍是"宁可丢掉尾部输出，也不让整个 job 挂死"。
        var drained = await DrainAsync(stdoutTask, stderrTask).ConfigureAwait(false);

        if (!exited)
        {
            throw new TimeoutException(string.Create(
                CultureInfo.InvariantCulture,
                $"命令超时（{timeout.TotalSeconds:0}s）：{command}"));
        }

        var stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
        var stderr = stderrTask.IsCompletedSuccessfully
            ? stderrTask.Result
            : drained
                ? string.Empty
                : "（输出未在宽限内结束：可能有子进程仍持有管道）";
        return new CliResult(command, process.ExitCode, stdout, stderr);
    }

    // 等两条输出流读完，最多 20 秒；返回 false 表示超时放弃。
    private static async Task<bool> DrainAsync(params Task<string>[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>查询某模块的在线版本（按源返回顺序，最新在前）。</summary>
    /// <param name="runPath">运行目录。</param>
    /// <param name="module">模块名（如 nginx）。</param>
    /// <returns>版本号列表（至少一个）。</returns>
    public static async Task<IReadOnlyList<string>> FetchVersionsAsync(string runPath, string module)
    {
        // 空列表要重试：商店接口偶发直接回"在线版本（0）"（exit=0，与"这个模块真没有版本"
        // 长得一模一样），实测 CI 上 ollama 因此整组用例红在版本号解析上。
        // 单次查询 5 秒级，重试 3 次足以穿过副本抖动；真不可达时下面的异常仍会带原始输出。
        CliResult? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            last = await RunAsync(runPath, TimeSpan.FromMinutes(5), "pkg", "fetch", module).ConfigureAwait(false);
            last.EnsureSuccess($"查询 {module} 在线版本");

            var found = VersionLine
                .Matches(last.StdOut)
                .Select(m => m.Groups[1].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (found.Count > 0)
                return found;

            if (attempt < 3)
                await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            $"pkg fetch {module} 没解析出任何版本（源不可达？包名写错？）。原始输出：{Environment.NewLine}{CliResult.Clip(last!.All)}");
    }

    /// <summary>
    /// 取"最新版本"：按**数字段**逐段比大小，而不是交给 <see cref="Version"/> 解析。
    /// </summary>
    /// <remarks>
    /// 为什么不硬编码版本：包会过期（源里下架），硬编码的用例会在某个平静的周二变红，
    /// 而那种红与产品无关，只会训练人去忽略这组测试。取最新还顺带覆盖了"新版本能不能用"。
    /// <para>
    /// 为什么不用 <see cref="Version.TryParse"/>：它要求**至少两段**（<c>major.minor</c>），
    /// 单段的 <c>"25"</c> 会被判成解析失败并被过滤掉。java 源里正好是
    /// <c>25</c> / <c>8.0.432</c> / <c>1</c> 三个版本——过滤掉 <c>25</c> 后只剩 <c>8.0.432</c>，
    /// 于是"取最新"实际装到了 **JDK 8**，而单文件源码启动（<c>java Main.java</c>）是 Java 11+
    /// 的特性，两条用例当场红在一句与版本无关的「找不到主类」上。实测代价：一整轮 CI 归因。
    /// </para>
    /// <para>
    /// 按数字段比较则 <c>25</c> → <c>[25]</c>、<c>8.0.432</c> → <c>[8,0,432]</c>，缺的段按 0 补齐，
    /// 直接可比，不需要上游把版本号写成某种格式。这也顺带修掉了「带后缀的版本号
    /// （<c>1.27.5-rc1</c>）比纯数字版本号小」这类错误排序。
    /// </para>
    /// </remarks>
    /// <param name="versions">版本列表。</param>
    /// <returns>最新版本。</returns>
    public static string PickLatest(IReadOnlyList<string> versions)
    {
        if (versions.Count == 0)
            throw new ArgumentException("版本列表为空，无法选最新版本", nameof(versions));

        return versions
            .Select(v => (Raw: v, Key: VersionKey(v)))
            .OrderByDescending(x => x.Key, NumericKeyComparer.Instance)
            .First().Raw;
    }

    /// <summary>
    /// 把版本号切成可比较的数字段：<c>"8.0.432"</c> → <c>[8,0,432]</c>、<c>"25"</c> → <c>[25]</c>。
    /// </summary>
    /// <remarks>
    /// 非数字前缀一律跳过（<c>v1.2.3</c> → <c>[1,2,3]</c>）；单段内部只取开头的连续数字，
    /// 因此 <c>1.27.5-rc1</c> → <c>[1,27,5]</c>——后缀是"预发布"标记，不参与比大小。
    /// 全非数字（例如 <c>latest</c>）返回空段，比较时视为 0，不会让选版本这一步抛异常。
    /// </remarks>
    /// <param name="raw">原始版本串。</param>
    /// <returns>数字段。</returns>
    internal static IReadOnlyList<int> VersionKey(string raw)
    {
        // 先跳过整串的前导非数字（v1.2.3 → 从 "1" 开始）：否则第一段会变成 [0]，
        // 于是 v1.2.3 被当成"0.x.x"，比任何版本都旧。
        var start = 0;
        while (start < raw.Length && !char.IsAsciiDigit(raw[start]))
            start++;

        if (start == raw.Length)
            return [0];

        var segments = new List<int>();
        foreach (var part in raw[start..].Split('.', '-', '_', '+'))
        {
            var digits = 0;
            while (digits < part.Length && char.IsAsciiDigit(part[digits]))
                digits++;

            // int.TryParse 而不是 Parse：位数异常长的段（构建号/时间戳）不该让整个测试崩掉。
            segments.Add(digits > 0 && int.TryParse(part.AsSpan(0, digits), out var value) ? value : 0);
        }
        return segments;
    }

    /// <summary>逐段比大小；段数不同时缺的段按 0 补齐（<c>[25]</c> 与 <c>[25,0,0]</c> 相等）。</summary>
    private sealed class NumericKeyComparer : IComparer<IReadOnlyList<int>>
    {
        /// <summary>共享实例。</summary>
        public static readonly NumericKeyComparer Instance = new();

        /// <inheritdoc />
        public int Compare(IReadOnlyList<int>? x, IReadOnlyList<int>? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            for (var i = 0; i < Math.Max(x.Count, y.Count); i++)
            {
                var left = i < x.Count ? x[i] : 0;
                var right = i < y.Count ? y[i] : 0;
                if (left != right) return left.CompareTo(right);
            }
            return 0;
        }
    }

    /// <summary>安装模块并返回解压目录（<c>pkg install</c> 成功即已解压并登记）。</summary>
    /// <param name="runPath">运行目录。</param>
    /// <param name="module">模块名。</param>
    /// <param name="version">版本。</param>
    /// <returns>安装结果与输出。</returns>
    public static async Task<CliResult> InstallAsync(string runPath, string module, string version)
    {
        var result = await RunAsync(runPath, TimeSpan.FromMinutes(20), "pkg", "install", module, version)
            .ConfigureAwait(false);
        return result.EnsureSuccess($"安装 {module} {version}");
    }

    /// <summary>取该模块的最新版本并安装，返回实际装上的版本。</summary>
    /// <remarks>
    /// 为什么不写成「FetchVersions → PickLatest → Install」三句：那是两次独立的商店查询，
    /// 实测 one-env 后端各副本的版本表并不一致——fetch 里列着的最新 mysql（26.10.0.1）到
    /// install 时回「远端可能无该版本」，整条 phpMyAdmin 用例就红在一句与产品无关的版本号上。
    /// 命中这种目录漂移就重新取列表再试（最多 3 次）；其它失败原样抛出，不掩盖真故障。
    /// </remarks>
    /// <param name="runPath">运行目录。</param>
    /// <param name="module">模块名。</param>
    /// <returns>实际安装的版本号。</returns>
    public static async Task<string> InstallLatestAsync(string runPath, string module)
    {
        for (var attempt = 1; ; attempt++)
        {
            var version = PickLatest(await FetchVersionsAsync(runPath, module).ConfigureAwait(false));
            var result = await RunAsync(
                runPath, TimeSpan.FromMinutes(20), "pkg", "install", module, version).ConfigureAwait(false);
            if (result.ExitCode == 0)
                return version;
            if (attempt >= 3 || !result.All.Contains("未找到模块", StringComparison.Ordinal))
                result.EnsureSuccess($"安装 {module} {version}");
        }
    }

    // 定位顺序：显式环境变量 → 从测试输出目录向上找仓库根下的 bin（Debug/Release 都认）。
    private static string ResolveExe()
    {
        var fromEnv = Environment.GetEnvironmentVariable(CliPathVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            if (!File.Exists(fromEnv))
                throw new FileNotFoundException($"{CliPathVariable} 指向的 CLI 不存在：{fromEnv}", fromEnv);
            return fromEnv;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FlyEnv.slnx")))
            {
                var binRoot = Path.Combine(dir.FullName, "src", "FlyEnv.Cli", "bin");
                if (Directory.Exists(binRoot))
                {
                    var found = Directory
                        .GetFiles(binRoot, "flyenv.exe", SearchOption.AllDirectories)
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    if (found is not null)
                        return found;
                }
            }
            dir = dir.Parent;
        }

        throw new FileNotFoundException(
            $"找不到 flyenv.exe。请先构建 src/FlyEnv.Cli，或设置 {CliPathVariable} 指向它。测试输出目录：{AppContext.BaseDirectory}");
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // 已经退出：竞态而已，超时异常的语义不受影响。
        }
        catch (NotSupportedException)
        {
            // 平台不支持整树 kill：同样不掩盖超时结论。
        }
    }
}
