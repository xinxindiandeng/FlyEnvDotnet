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
    /// 退出码非 0 时抛异常，异常消息里带命令行 + 两股输出。
    /// </summary>
    /// <remarks>
    /// 为什么把输出塞进异常消息：CI 上失败只会看到断言消息，看不到进程输出。
    /// 只写"安装失败"这种话，等于让人去重跑一遍才能知道原因——而重跑要再下几百 MB。
    /// </remarks>
    /// <param name="what">正在做的事（人类可读）。</param>
    /// <returns>自身（成功时）。</returns>
    public CliResult EnsureSuccess(string what)
    {
        if (ExitCode == 0)
            return this;
        throw new InvalidOperationException(
            string.Create(CultureInfo.InvariantCulture,
                $"{what} 失败：exit={ExitCode}{Environment.NewLine}命令：{Command}{Environment.NewLine}输出：{Clip(All)}"));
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

        var command = ExePath + " " + string.Join(' ', psi.ArgumentList);
        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw new TimeoutException(
                string.Create(CultureInfo.InvariantCulture, $"命令超时（{timeout.TotalSeconds:0}s）：{command}"));
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new CliResult(command, process.ExitCode, stdout, stderr);
    }

    /// <summary>查询某模块的在线版本（按源返回顺序，最新在前）。</summary>
    /// <param name="runPath">运行目录。</param>
    /// <param name="module">模块名（如 nginx）。</param>
    /// <returns>版本号列表（至少一个）。</returns>
    public static async Task<IReadOnlyList<string>> FetchVersionsAsync(string runPath, string module)
    {
        var result = await RunAsync(runPath, TimeSpan.FromMinutes(5), "pkg", "fetch", module).ConfigureAwait(false);
        result.EnsureSuccess($"查询 {module} 在线版本");

        var versions = VersionLine
            .Matches(result.StdOut)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (versions.Count == 0)
        {
            throw new InvalidOperationException(
                $"pkg fetch {module} 没解析出任何版本（源不可达？包名写错？）。原始输出：{Environment.NewLine}{CliResult.Clip(result.All)}");
        }
        return versions;
    }

    /// <summary>
    /// 取"最新版本"：优先按 <see cref="Version"/> 语义比大小，退化时用源返回的第一个。
    /// </summary>
    /// <remarks>
    /// 为什么不硬编码版本：包会过期（源里下架），硬编码的用例会在某个平静的周二变红，
    /// 而那种红与产品无关，只会训练人去忽略这组测试。取最新还顺带覆盖了"新版本能不能用"。
    /// </remarks>
    /// <param name="versions">版本列表。</param>
    /// <returns>最新版本。</returns>
    public static string PickLatest(IReadOnlyList<string> versions)
    {
        var parsed = versions
            .Select(v => (Raw: v, Ok: Version.TryParse(v, out var parsedVersion), Version: parsedVersion))
            .Where(x => x.Ok)
            .OrderByDescending(x => x.Version)
            .ToList();
        return parsed.Count > 0 ? parsed[0].Raw : versions[0];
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
