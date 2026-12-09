using System.Diagnostics;
using System.Globalization;
using System.Text;
using FlyEnv.Core.Errors;

namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 命令执行服务（开发文档 I1 / 安全编码 §9）。
/// 统一封装进程执行；所有外部命令经 ArgumentList 参数数组，禁止 shell 拼接（FLY-RED-4）。
/// 超时经 CancelAfter 触发树杀，且用户取消（ct）必须上抛（FLY1006）。
/// </summary>
public sealed class CommandExecutionService : ICommandExecutor
{
    private readonly CommandExecutionOptions _options;

    /// <summary>构造命令执行服务。</summary>
    /// <param name="options">执行选项。</param>
    public CommandExecutionService(CommandExecutionOptions? options = null)
        => _options = options ?? new CommandExecutionOptions();

    /// <inheritdoc />
    public async Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.FileName))
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.command.emptyFile"),
                Message = InfrastructureStrings.CommandFileNameEmpty,
            });

        // 安全：参数数组形式，禁止拼接为单字符串（FLY-RED-4）。
        var psi = new ProcessStartInfo
        {
            FileName = request.FileName,
            UseShellExecute = request.UseShellExecute,
            RedirectStandardOutput = !request.UseShellExecute,
            RedirectStandardError = !request.UseShellExecute,
            CreateNoWindow = true,
        };
        ConfigureEntryPoint(psi, request);
        if (request.WorkingDirectory is not null)
            psi.WorkingDirectory = request.WorkingDirectory;
        foreach (var (key, value) in request.Environment)
            psi.Environment[key] = value;

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start())
            return new CommandResult { ExitCode = -1 };

        // 超时控制：链接用户 ct 与软超时；超时触发树杀。请求级超时优先（见 CommandRequest.TimeoutSeconds）。
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(request.TimeoutSeconds ?? _options.SoftTimeoutSeconds));

        // 关键：读流必须与"等待退出"**并行**。
        // 若先 WaitForExitAsync 再 ReadToEndAsync，子进程输出一旦超过管道缓冲（Windows 匿名管道默认
        // 4 KiB；实测约 6.5 KB 起阻塞）就会写阻塞、永不退出 → 父进程只能等到软超时再树杀。
        // 表现：输出少的命令一切正常，输出多的命令必报 TimedOut（回归用例见
        // CommandExecutionServiceOutputTests）。
        // 同时读法是**有上限**的：只保留前 64 KiB，其余继续读出丢弃——既排空管道（否则照样背压），
        // 又不会因为一条 1 GB 输出的命令把内存吃穿。
        Task<string> stdoutTask = Task.FromResult(string.Empty);
        Task<string> stderrTask = Task.FromResult(string.Empty);
        if (!request.UseShellExecute)
        {
            stdoutTask = ReadCappedAsync(process.StandardOutput, MaxOutputChars);
            stderrTask = ReadCappedAsync(process.StandardError, MaxOutputChars);
        }

        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 仅超时（非用户取消）才树杀并标记超时。
            timedOut = true;
            await ProcessTreeHelper.KillTreeAsync(process.Id, CancellationToken.None).ConfigureAwait(false);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // 用户取消时进程可能仍存活：读任务不等待，但要观察掉异常
            // （process 随后被 Dispose，读任务会以 ObjectDisposedException 结束）。
            ObserveQuietly(stdoutTask);
            ObserveQuietly(stderrTask);
        }

        string stdout = string.Empty;
        string stderr = string.Empty;
        if (!request.UseShellExecute)
        {
            try
            {
                stdout = await stdoutTask.ConfigureAwait(false);
                stderr = await stderrTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                stderr = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.ReadOutputFailed, ex.Message);
            }
        }

        return new CommandResult
        {
            ExitCode = process.ExitCode,
            StandardOutput = stdout,
            StandardError = stderr,
            TimedOut = timedOut,
        };
    }

    /// <inheritdoc />
    public async Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.FileName))
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.command.emptyFile"),
                Message = InfrastructureStrings.CommandFileNameEmpty,
            });

        var psi = new ProcessStartInfo
        {
            FileName = request.FileName,
            UseShellExecute = request.UseShellExecute,
            CreateNoWindow = true,
            // 决策：**重定向**而不是让子进程继承父进程的标准句柄。
            // 继承会带来两类真实故障（2026-12-03 实测）：
            // ① `flyenv service start nginx | grep …` 永不返回 —— 管道写端被 nginx 继承，
            //    调用方要等到服务退出才收到 EOF（守护型服务 = 永久挂起）；
            // ② 无窗口宿主下父进程的控制台关闭事件会波及子进程。
            // 重定向后由 DrainAndDisposeAsync 持续排空，既解除 4 KiB 管道背压，
            // 又不让子进程持有调用方的句柄。
            RedirectStandardOutput = !request.UseShellExecute,
            RedirectStandardError = !request.UseShellExecute,
        };
        ConfigureEntryPoint(psi, request);
        if (request.WorkingDirectory is not null)
            psi.WorkingDirectory = request.WorkingDirectory;
        foreach (var (key, value) in request.Environment)
            psi.Environment[key] = value;

        // 不设 EnableRaisingEvents —— 无 Exited 订阅时它会白注册一个等待句柄。
        // 注意这里**不能** using：Process.Dispose() 会连带关掉 StandardOutput/StandardError 的读端，
        // 子进程下一次写 stdout 就会拿到 ERROR_BROKEN_PIPE（php-cgi/mysqld 都可能因此早退）。
        // 释放推迟到排空任务结束（= 子进程退出）后，见 DrainAndDisposeAsync。
        var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            process.Dispose();
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.command.spawnFailed"),
                Message = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.SpawnTreeFailed, request.FileName),
            });
        }

        // 取 PID 后立刻交出进程对象的所有权：排空 + 释放由后台任务负责。
        var pid = process.Id;
        if (!request.UseShellExecute)
            _ = DrainAndDisposeAsync(process, request.StderrTail);
        else
            process.Dispose();

        // 不等待退出；返回 PID（孤儿治理由 A1 心跳 + Reconciler 兜底）。
        await Task.Yield();
        return pid;
    }

    // 排空子进程 stdout/stderr，流结束（= 子进程退出）后释放 Process。
    // stdout 一律只读不存（服务日志由各自的 log 文件承担，这里的目的纯粹是「管道不能没人读」）；
    // stderr 在给了收集器时留一份尾巴，理由见 BoundedTextTail 的注释。
    private static async Task DrainAndDisposeAsync(Process process, BoundedTextTail? stderrTail)
    {
        try
        {
            var stderrDrain = stderrTail is null
                ? DiscardAsync(process.StandardError.BaseStream)
                : CaptureAsync(process.StandardError.BaseStream, stderrTail);
            await Task.WhenAll(DiscardAsync(process.StandardOutput.BaseStream), stderrDrain).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // 子进程被强杀 / 句柄提前失效：排空任务本身没有返回值，异常无需上报。
        }
        finally
        {
            try { process.Dispose(); } catch (InvalidOperationException) { /* 已释放 */ }
        }
    }

    // 读到底并把内容塞进有界尾巴（越界的旧内容由尾巴自己丢弃）。
    private static async Task CaptureAsync(Stream stream, BoundedTextTail tail)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        var buffer = new char[4096];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0)
                return;
            tail.Append(buffer.AsSpan(0, read));
        }
    }

    // 读到底并丢弃（固定缓冲，内存不随输出量增长）。
    private static async Task DiscardAsync(Stream stream)
    {
        var buffer = new byte[8192];
        while (await stream.ReadAsync(buffer).ConfigureAwait(false) > 0)
        {
            // 丢弃。
        }
    }

    /// <inheritdoc />
    public Task KillTreeAsync(int pid, CancellationToken ct)
        => ProcessTreeHelper.KillTreeAsync(pid, ct);

    /// <inheritdoc />
    public bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
            return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false; // 进程不存在（已退出）。
        }
    }

    /// <inheritdoc />
    public async Task WaitForExitAsync(int pid, CancellationToken ct)
    {
        if (pid <= 0)
            return;
        Process p;
        try
        {
            p = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return; // 已退出/不存在：立即返回。
        }

        using (p)
        {
            try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
            catch (InvalidOperationException) { /* 进程已退出（竞态窗口）：视为已等待完成。 */ }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter)
        => ProcessTreeHelper.SearchProcesses(nameFilter);

    // 输出上限（字符）：保留前 N 个，其余读出来丢掉（必须读完，否则子进程会被管道背压卡住）。
    private const int MaxOutputChars = 64 * 1024;

    /// <summary>
    /// 决定进程入口：普通可执行文件走参数数组；Windows 的批处理入口包一层 <c>cmd.exe</c>。
    /// </summary>
    /// <param name="psi">已填好重定向等选项的启动信息。</param>
    /// <param name="request">原始请求。</param>
    /// <remarks>
    /// 为什么必须处理批处理：<c>.bat</c>/<c>.cmd</c> 不是可执行映像，
    /// <c>Process.Start</c> 会直接抛 <c>Win32Exception</c>（"指定的可执行文件不是有效的应用程序"）。
    /// 而 tomcat / emqx / nacos 这类模块的入口恰恰是批处理 —— 不包一层，
    /// 它们在 Windows 上永远起不来，表现是"点启动就失败"，且错误信息看不出原因。
    /// <para>
    /// 为什么这里必须用 <see cref="ProcessStartInfo.Arguments"/> 原始字符串而不是
    /// <see cref="ProcessStartInfo.ArgumentList"/>：<c>cmd /s /c</c> 的语义是
    /// "剥掉首尾引号后整体执行"，而 ArgumentList 会把内层引号转义成 <c>\"</c>，
    /// cmd 于是认不出脚本路径（实测现象：提示 <c>'C:\...' 不是内部或外部命令</c>）。
    /// 这是 cmd 的语法要求，不是"图省事拼接"——所有路径与参数都在引号内逐项加入，
    /// 且入口路径由产品自己解析得出，不含用户可控的引号。
    /// </para>
    /// </remarks>
    private static void ConfigureEntryPoint(ProcessStartInfo psi, CommandRequest request)
    {
        if (OperatingSystem.IsWindows() && IsBatchScript(request.FileName))
        {
            psi.FileName = Path.Combine(System.Environment.SystemDirectory, "cmd.exe");
            psi.Arguments = BuildBatchCommandLine(request.FileName, request.Arguments);
            return;
        }

        foreach (var arg in request.Arguments)
            psi.ArgumentList.Add(arg);
    }

    // 只认扩展名：不做"内容嗅探"，避免把用户误命名为 .bat 的二进制当成脚本执行。
    private static bool IsBatchScript(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase);
    }

    // 生成 `cmd /d /s /c ""<script>" <arg> <arg>"`：
    // /d 跳过 AutoRun 注册表项（否则用户机器上的 AutoRun 会被执行一次），
    // /s 保留内层引号，最外层那一对引号正是 /s 要求被剥掉的。
    private static string BuildBatchCommandLine(string scriptPath, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder(scriptPath.Length + 32);
        builder.Append("/d /s /c \"\"").Append(scriptPath).Append('"');

        foreach (var argument in arguments)
        {
            builder.Append(' ');
            if (argument.Length > 0 && argument.AsSpan().IndexOfAny(' ', '\t', '"') >= 0)
                builder.Append('"').Append(argument).Append('"');
            else
                builder.Append(argument);
        }

        return builder.Append('"').ToString();
    }

    // 读取流直到 EOF，但只保留前 maxChars 个字符。
    private static async Task<string> ReadCappedAsync(StreamReader reader, int maxChars)
    {
        var builder = new StringBuilder(Math.Min(maxChars, 8 * 1024));
        var buffer = new char[8 * 1024];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0)
                break;

            if (builder.Length < maxChars)
                builder.Append(buffer, 0, Math.Min(read, maxChars - builder.Length));
        }

        return builder.ToString();
    }

    // 不阻塞地观察任务异常（取消路径下读任务可能随进程释放而失败，避免未观察任务异常噪声）。
    private static void ObserveQuietly(Task task)
        => _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
