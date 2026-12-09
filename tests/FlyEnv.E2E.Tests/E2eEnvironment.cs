using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>一次 HTTP 探测的结果（只保留断言要用的三样）。</summary>
/// <param name="Status">状态码。</param>
/// <param name="Body">响应正文。</param>
/// <param name="Headers">需要的响应头快照（Cache-Control 等）。</param>
public sealed record HttpProbe(int Status, string Body, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>取一个响应头（不存在返回空串）。</summary>
    /// <param name="name">头名。</param>
    /// <returns>头值。</returns>
    public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : string.Empty;
}

/// <summary>
/// E2E 的运行环境工具：隔离目录、空闲端口、找模块里的可执行文件、HTTP/TCP 探测、外部进程执行。
/// </summary>
/// <remarks>
/// 这一层只提供"观测手段"，不含任何断言——断言留在各场景里，
/// 这样看一个用例就能知道它到底保证了什么。
/// </remarks>
internal static class E2eEnvironment
{
    /// <summary>MySQL 官方 Windows 包在含非 ASCII 的路径下会截断自身路径（basedir 落到盘根）。</summary>
    /// <remarks>
    /// 这是踩过的硬约束：`G:\学习demo\...` 下跑 mysqld 会报
    /// "Can't find error-message file 'G:\share\...'"。与其让它在 CI 里以一句看不懂的
    /// 错误收场，不如在造目录时就拒绝——失败原因必须与真实原因一致。
    /// </remarks>
    private const string RunRootVariable = "FLYENV_E2E_RUNROOT";

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        // 127.0.0.1 不该走系统代理：CI/企业机上配了 HTTP_PROXY 时，
        // 请求会被转到代理再回来，探测结果就不再是"本机 nginx 的应答"。
        UseProxy = false,
        AllowAutoRedirect = true,
        ConnectTimeout = TimeSpan.FromSeconds(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    /// <summary>CLI 可执行文件所在目录（模块目录相对它推导）。</summary>
    public static string CliDirectory => Path.GetDirectoryName(FlyEnvCli.ExePath)!;

    /// <summary>
    /// 全部场景共用的下载目录（压缩包只下这一次）。
    /// </summary>
    /// <remarks>
    /// 为什么可以共享：各场景的**运行目录**必须隔离（站点、data、日志互不干扰），
    /// 但压缩包是只读产物，<c>DownloadService.TryReuseExistingAsync</c> 会按 sha256
    /// 校验后直接复用（"把再下一遍降为一次哈希计算"）。
    /// 不共享的代价是实测可见的：mysql 单包 ~250MB，mysql 场景与 phpmyadmin 场景各下一次。
    /// <para>
    /// 前提是**串行**执行（AssemblyInfo 已禁用并行）：两个场景同时写同一个 .part 会互相破坏。
    /// </para>
    /// </remarks>
    public static string SharedDownloadsDir { get; } = CreateSharedDownloads();

    private static string CreateSharedDownloads()
    {
        var dir = Path.Combine(RunRoot(), "flyenv-e2e-downloads");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // 运行根：CI 的 RUNNER_TEMP 是 ASCII 短路径；Path.GetTempPath() 在中文用户名下不是。
    private static string RunRoot()
    {
        var root = Environment.GetEnvironmentVariable(RunRootVariable);
        if (string.IsNullOrWhiteSpace(root))
            root = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath();

        root = Path.GetFullPath(root);
        if (!IsAscii(root))
        {
            throw new InvalidOperationException(
                $"运行根目录含非 ASCII 字符，MySQL 官方包会截断路径而无法启动：{root}。" +
                $"请把 {RunRootVariable} 或 RUNNER_TEMP 指到纯英文路径（如 C:\\flyenv-e2e）。");
        }
        return root;
    }

    /// <summary>
    /// 造一个干净的场景运行目录（<c>&lt;root&gt;/flyenv-e2e/&lt;name&gt;</c>）。
    /// </summary>
    /// <param name="name">场景名（只用 ASCII 与短横线）。</param>
    /// <returns>已创建且为空的目录绝对路径。</returns>
    public static string CreateRunPath(string name)
    {
        var path = Path.Combine(RunRoot(), "flyenv-e2e", name);
        DeleteDirectory(path);
        Directory.CreateDirectory(path);

        // 记一行环境事实：site conf 里有 `listen [::]`，而**禁用了 IPv6 的机器上
        // nginx 会因为 bind 失败整体退出**（不是这个站点不工作，是全部站点都不工作）。
        // 每个场景开头记一次，出现那种红时就能一眼分清「产品缺陷」与「这台机器没有 IPv6」。
        RecordProgress(string.Create(
            CultureInfo.InvariantCulture,
            $"[env] ipv6-bind={CanListenIpv6()} os={Environment.OSVersion.Version} scene={name}"));

        return path;
    }

    /// <summary>
    /// 本机是否真的能监听 IPv6（不只是「OS 声称支持」）。
    /// </summary>
    /// <returns>true=能绑定 <c>[::]:0</c>。</returns>
    /// <remarks>
    /// 判定方式与 nginx 启动时一模一样：真去 bind 一次。查注册表/读环境变量都不算数——
    /// 这里要回答的是「nginx 这一行写进 conf 会不会让它起不来」。
    /// </remarks>
    public static bool CanListenIpv6()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            socket.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>取一个当前空闲的本地端口。</summary>
    /// <returns>端口号。</returns>
    /// <remarks>
    /// 不写死 8080 这类常见端口：开发机与 CI 都有别的进程在听。
    /// 也不从 1 开始找：那会撞上 80/443 的系统服务。用内核挑一个空闲端口，
    /// 拿完立刻释放（存在极小的竞争窗口，E2E 级别可以接受）。
    /// </remarks>
    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// 在 <c>&lt;runPath&gt;/modules/&lt;module&gt;</c> 下递归找可执行文件。
    /// </summary>
    /// <remarks>
    /// 为什么递归而不是拼固定路径：解压目录名不稳定（<c>mysql-8.4.13.1</c> / <c>8.4.13.1</c>
    /// 两种都出现过，取决于包内 wrapper 层数）。按名字找是唯一与包结构无关的定位方式。
    /// </remarks>
    /// <param name="runPath">运行目录。</param>
    /// <param name="module">模块名（如 mysql）。</param>
    /// <param name="fileName">可执行文件名（如 mysql.exe）。</param>
    /// <returns>绝对路径。</returns>
    public static string FindModuleExecutable(string runPath, string module, string fileName)
    {
        var moduleRoot = Path.Combine(runPath, "modules", module);
        if (!Directory.Exists(moduleRoot))
            throw new DirectoryNotFoundException($"模块目录不存在（安装没成功？）：{moduleRoot}");

        var found = Directory.GetFiles(moduleRoot, fileName, SearchOption.AllDirectories);
        if (found.Length == 0)
        {
            var layout = string.Join(", ", Directory.GetDirectories(moduleRoot).Select(d => Path.GetFileName(d)));
            throw new FileNotFoundException(
                $"{moduleRoot} 下找不到 {fileName}。一级目录：{layout}");
        }
        return found[0];
    }

    /// <summary>
    /// 在 <c>&lt;runPath&gt;/modules/&lt;module&gt;</c> 下找"含某个特征文件的目录"（无 exe 的应用用它定位）。
    /// </summary>
    /// <remarks>
    /// 为什么需要：phpMyAdmin 没有可执行文件，站点根必须指向"含 index.php 的那一层"。
    /// 包内常多一层 wrapper（<c>phpMyAdmin-5.2.2-all-languages/</c>），拼固定路径必然错位。
    /// </remarks>
    /// <param name="runPath">运行目录。</param>
    /// <param name="module">模块名。</param>
    /// <param name="markerFile">特征文件名（如 config.sample.inc.php）。</param>
    /// <returns>目录绝对路径。</returns>
    public static string FindModuleDirectoryWith(string runPath, string module, string markerFile)
    {
        var moduleRoot = Path.Combine(runPath, "modules", module);
        if (!Directory.Exists(moduleRoot))
            throw new DirectoryNotFoundException($"模块目录不存在（安装没成功？）：{moduleRoot}");

        var hit = Directory.GetFiles(moduleRoot, markerFile, SearchOption.AllDirectories).FirstOrDefault();
        if (hit is null)
        {
            var layout = string.Join(", ", Directory.GetDirectories(moduleRoot).Select(d => Path.GetFileName(d)));
            throw new FileNotFoundException($"{moduleRoot} 下找不到 {markerFile}。一级目录：{layout}");
        }
        return Path.GetDirectoryName(hit)!;
    }

    /// <summary>
    /// 读一个"正被别的进程写着"的文本文件（日志）。
    /// </summary>
    /// <param name="path">文件路径。</param>
    /// <returns>全文。</returns>
    /// <remarks>
    /// 为什么不能用 <see cref="File.ReadAllTextAsync(string, CancellationToken)"/>：
    /// Windows 上 nginx 一直握着 access_log 的写句柄，默认只请求「独占」以外的读共享时会直接
    /// 抛 <c>IOException: The process cannot access the file … used by another process</c>。
    /// 这不是被测产品的缺陷——日志本来就该在写入时可读（Linux 上一直如此），
    /// 所以这里显式要求 <see cref="FileShare.ReadWrite"/> | <see cref="FileShare.Delete"/>。
    /// </remarks>
    public static async Task<string> ReadSharedTextAsync(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    // 同 ReadSharedTextAsync 的理由：拷贝"正在被写"的日志也必须放宽共享模式。
    private static void CopyShared(string source, string destination)
    {
        using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    /// <summary>带 <c>Host</c> 头做一次 GET（HTTP 层用 Host 匹配站点，不改系统 hosts）。</summary>
    /// <param name="url">完整 URL（127.0.0.1:端口）。</param>
    /// <param name="host">要冒充的域名。</param>
    /// <returns>探测结果。</returns>
    public static Task<HttpProbe> GetAsync(string url, string host) => SendAsync(HttpMethod.Get, url, host, null);

    /// <summary>带 <c>Host</c> 头发送请求（可选表单正文）。</summary>
    /// <param name="method">方法。</param>
    /// <param name="url">完整 URL。</param>
    /// <param name="host">要冒充的域名；空则不设 Host 头。</param>
    /// <param name="form">表单字段（null=无正文）。</param>
    /// <returns>探测结果。</returns>
    public static async Task<HttpProbe> SendAsync(
        HttpMethod method, string url, string host, IReadOnlyDictionary<string, string>? form)
    {
        using var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(host))
            request.Headers.Host = host;
        if (form is not null)
            request.Content = new FormUrlEncodedContent(form);

        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
            headers[header.Key] = string.Join(", ", header.Value);

        return new HttpProbe((int)response.StatusCode, body, headers);
    }

    /// <summary>发送一段 JSON 正文（REST 型服务用，如 ollama / meilisearch / consul 的 KV 写入）。</summary>
    /// <param name="method">方法。</param>
    /// <param name="url">URL。</param>
    /// <param name="json">JSON 文本。</param>
    /// <returns>探测结果。</returns>
    public static async Task<HttpProbe> SendJsonAsync(HttpMethod method, string url, string json)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
            headers[header.Key] = string.Join(", ", header.Value);

        return new HttpProbe((int)response.StatusCode, body, headers);
    }

    /// <summary>发送一段纯文本正文（Consul KV 这类"正文即值"的接口用）。</summary>
    /// <param name="method">方法。</param>
    /// <param name="url">URL。</param>
    /// <param name="text">正文。</param>
    /// <returns>探测结果。</returns>
    public static async Task<HttpProbe> SendTextAsync(HttpMethod method, string url, string text)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(text, Encoding.UTF8, "text/plain"),
        };

        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
            headers[header.Key] = string.Join(", ", header.Value);

        return new HttpProbe((int)response.StatusCode, body, headers);
    }

    /// <summary>轮询到 HTTP 有响应（任意状态码）或超时。</summary>
    /// <param name="url">URL。</param>
    /// <param name="host">Host 头。</param>
    /// <param name="timeout">超时。</param>
    /// <returns>最后一次探测结果。</returns>
    public static async Task<HttpProbe> WaitForHttpAsync(string url, string host, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                return await GetAsync(url, host).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                last = ex;
            }
            catch (TaskCanceledException ex)
            {
                last = ex;
            }
            await Task.Delay(500).ConfigureAwait(false);
        }
        throw new TimeoutException($"等待 {url}（Host: {host}）在 {timeout.TotalSeconds:0}s 内没有响应：{last?.Message}");
    }

    /// <summary>轮询到 TCP 端口可连接（MySQL 这类没有 HTTP 的服务用）。</summary>
    /// <param name="port">端口。</param>
    /// <param name="timeout">超时。</param>
    /// <returns>是否连通。</returns>
    public static async Task<bool> WaitForPortAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
                return true;
            }
            catch (SocketException)
            {
                // 还没起来：继续等。
            }
            await Task.Delay(500).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>
    /// 跑一个外部可执行文件并收集输出（E2E 用它调 mysql 客户端这类"被测产品自己装的东西"）。
    /// </summary>
    /// <param name="exe">可执行文件。</param>
    /// <param name="workDir">工作目录。</param>
    /// <param name="timeout">超时。</param>
    /// <param name="args">参数。</param>
    /// <returns>退出码与输出。</returns>
    public static async Task<CliResult> RunProcessAsync(string exe, string workDir, TimeSpan timeout, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = Directory.Exists(workDir) ? workDir : Path.GetTempPath(),
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        var command = exe + " " + string.Join(' ', psi.ArgumentList);
        RecordProgress(command);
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
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // 同上：退出竞态不影响结论。
            }
        }

        // 与 FlyEnvCli.RunAsync 同一理由：读取必须有界，否则一条命令就能挂死整组用例。
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 放弃剩余输出：让用例带着"读不到输出"失败，而不是永远不返回。
        }

        if (!exited)
        {
            throw new TimeoutException(
                string.Create(CultureInfo.InvariantCulture, $"外部命令超时（{timeout.TotalSeconds:0}s）：{command}"));
        }

        return new CliResult(
            command,
            process.ExitCode,
            stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty,
            stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty);
    }

    /// <summary>
    /// 运行进度日志（每条 CLI 命令一行）。
    /// </summary>
    /// <remarks>
    /// 为什么需要它：E2E 一旦卡住，dotnet test 的控制台可能什么也拿不到
    /// （xunit 会捕获用例输出、管道也可能被服务进程占着）。而"最后执行到哪条命令"
    /// 恰恰是判断"卡在下载还是卡在启动"的唯一线索。落地成文件最省事：
    /// CI 里 {FLYENV_E2E_EVIDENCE} 或 artifact 都能把它带出来。
    /// </remarks>
    public static string ProgressLogPath => Path.Combine(RunRoot(), "e2e-progress.log");

    /// <summary>记录一条即将执行的命令（best-effort，不影响主流程）。</summary>
    /// <param name="command">命令行。</param>
    public static void RecordProgress(string command)
    {
        try
        {
            File.AppendAllText(
                ProgressLogPath,
                string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss}] {command}{Environment.NewLine}"),
                new UTF8Encoding(false));
        }
        catch (IOException)
        {
            // 进度日志是可选的诊断手段。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    /// <summary>
    /// 把运行目录里的"诊断必需文件"（站点 conf、站点日志）拷到证据目录，供 CI 当 artifact 上传。
    /// </summary>
    /// <remarks>
    /// 为什么需要：E2E 的失败原因常常在渲染出来的 conf 里（location 顺序、listen 端口、
    /// 日志路径），而运行目录用完即删。只留一句断言消息，排查时就只能靠重跑——
    /// 重跑要再下几百 MB，且失败未必复现。证据目录很小（几百 KB），上传成本可忽略。
    /// <para>只做 best-effort：拷不到不能影响"停止服务 + 删除运行目录"这两件正事。</para>
    /// </remarks>
    /// <param name="runPath">场景运行目录。</param>
    /// <param name="scenario">场景名（作为证据子目录）。</param>
    public static void CollectEvidence(string runPath, string scenario)
    {
        var target = Environment.GetEnvironmentVariable("FLYENV_E2E_EVIDENCE");
        if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(runPath))
            return;

        try
        {
            var root = Path.Combine(target, scenario);
            Directory.CreateDirectory(root);

            foreach (var dir in new[] { Path.Combine(runPath, "vhost", "nginx"), Path.Combine(runPath, "vhost", "logs") })
            {
                if (!Directory.Exists(dir))
                    continue;
                foreach (var file in Directory.GetFiles(dir))
                {
                    var destination = Path.Combine(root, Path.GetFileName(file));
                    if (File.Exists(destination))
                        continue; // 同名不覆盖：先到的场景优先，避免后一个把前一个的证据盖掉。
                    CopyShared(file, destination);
                }
            }

            // 进度日志是最重要的那一件：卡住时只能靠它回答"最后跑到哪条命令"。
            if (File.Exists(ProgressLogPath))
                File.Copy(ProgressLogPath, Path.Combine(root, "e2e-progress.log"), overwrite: true);

            // 模块自己的日志（nginx 的 logs/error.log 就是 bind 失败的唯一目击者）。
            // 用「相对路径打平成文件名」避免不同模块的 error.log 互相覆盖。
            var modulesRoot = Path.Combine(runPath, "modules");
            if (Directory.Exists(modulesRoot))
            {
                foreach (var file in Directory.EnumerateFiles(modulesRoot, "*.log", SearchOption.AllDirectories).Take(40))
                {
                    var flat = Path.GetRelativePath(runPath, file).Replace(Path.DirectorySeparatorChar, '_');
                    var destination = Path.Combine(root, flat);
                    if (File.Exists(destination))
                        continue;
                    CopyShared(file, destination);
                }
            }
        }
        catch (IOException)
        {
            // 证据是可选的：拷不动就放弃，不改变用例结论。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    /// <summary>尽力删除目录（Windows 上进程刚停时句柄可能还没释放，重试几次）。</summary>
    /// <param name="path">目录。</param>
    public static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 5)
            {
                Thread.Sleep(200 * attempt);
            }
            catch (IOException)
            {
                // 清不掉只是残留（CI 是一次性 runner），不掩盖用例结论。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }

    private static bool IsAscii(string value) => value.All(c => c < 128);
}
