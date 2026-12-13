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

        // Windows：常驻服务的 stdout/stderr 一律落到**文件**，绝不留父进程的匿名管道。
        // 为什么（2026-12-12 实测 RabbitMQ 4.4.1 起不来）：管道读端属于拉起它的进程，
        // 而 `flyenv service start` 是一次性命令——CLI 一退出读端就关，Erlang 的 console
        // logger 再写 standard_io 直接 badarg，broker 卡死在 "Starting RabbitMQ"，
        // 5672 永不监听（同一份包用 `Start-Process -RedirectStandardOutput 文件` 起就正常）。
        // 把两个流指向文件后无人读也不会断，日志尾巴改由 FollowLogAsync 跟随文件取得。
        // ponytail: 默认落在 %TEMP%；如需按模块归档，把路径提升为 CommandRequest 字段再接线即可。
        // 只对**绝对路径入口**生效：包装后由 cmd 解析命令，裸命令名靠 PATH 查找——
        // 而服务的 PATH 已被 EnvRenderer 重写（不含 System32），裸名会解析失败。
        // 这类入口保持原有管道行为（旧路径，无回归）。
        var spawnLog = OperatingSystem.IsWindows() && !request.UseShellExecute && Path.IsPathRooted(request.FileName)
            ? Path.Combine(Path.GetTempPath(), $"flyenv-spawn-{Guid.NewGuid():N}.log")
            : null;

        var psi = new ProcessStartInfo
        {
            FileName = request.FileName,
            UseShellExecute = request.UseShellExecute,
            CreateNoWindow = true,
            // 非 Windows 仍走管道：由 DrainAndDisposeAsync 持续排空，既解除 4 KiB 管道背压，
            // 又不让子进程持有调用方的句柄（否则 `service start nginx | grep …` 永不返回）。
            RedirectStandardOutput = !request.UseShellExecute && spawnLog is null,
            RedirectStandardError = !request.UseShellExecute && spawnLog is null,
        };
        if (spawnLog is null)
        {
            ConfigureEntryPoint(psi, request);
        }
        else
        {
            psi.FileName = Path.Combine(System.Environment.SystemDirectory, "cmd.exe");
            psi.Arguments = BuildCommandLine(request.FileName, request.Arguments, spawnLog);
        }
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
        if (spawnLog is not null)
        {
            // 包装后 cmd 才是我们直接创建的进程，真正对外服务的是它的子进程：
            // pid 必须指向服务本身，否则 Suspend 只挂住 cmd（服务照旧干活），
            // 存活监视也会盯错对象。找不到子进程（脚本瞬间跑完/稍后才拉起）就退回 cmd。
            pid = await ResolveServicePidAsync(process.Id, request.FileName).ConfigureAwait(false);
            _ = FollowLogAsync(process, spawnLog, request.StderrTail);
        }
        else if (!request.UseShellExecute)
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
        => BuildCommandLine(scriptPath, arguments, redirectLog: null);

    // 同一套引号规则，可选在末尾追加 `1>>"<log>" 2>&1`（把两个标准流钉在文件上）。
    // 条目既可以是 .bat/.cmd（cmd 直接执行脚本），也可以是 .exe（cmd 直接执行映像）。
    private static string BuildCommandLine(string entry, IReadOnlyList<string> arguments, string? redirectLog)
    {
        var builder = new StringBuilder(entry.Length + 32);
        builder.Append("/d /s /c \"\"").Append(entry).Append('"');

        foreach (var argument in arguments)
        {
            builder.Append(' ');
            if (argument.Length > 0 && argument.AsSpan().IndexOfAny(' ', '\t', '"') >= 0)
                builder.Append('"').Append(argument).Append('"');
            else
                builder.Append(argument);
        }

        if (redirectLog is not null)
            builder.Append(" 1>>\"").Append(redirectLog).Append("\" 2>&1");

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

    // cmd 拉起入口后子进程出现有延迟：轮询一小段时间按映像名取服务 pid。
    // 名字对不上（.bat 入口真正跑的是 erl/mysqld 等，名字天然不同）就退回包装进程 pid ——
    // 与旧行为一致，不会让启动因此失败。
    private static async Task<int> ResolveServicePidAsync(int wrapperPid, string entryPath)
    {
        var exeName = Path.GetFileNameWithoutExtension(entryPath);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var childPid = ProcessTreeHelper.FindChildPid(wrapperPid, exeName);
            if (childPid > 0)
                return childPid;
            await Task.Delay(100).ConfigureAwait(false);
        }
        return wrapperPid;
    }

    // 跟随子进程的日志文件：子进程还活着就继续等新内容，退出后读到 EOF 才收手。
    // 只做两件事——喂 stderr 尾巴（秒退诊断要用），以及退出后删掉临时文件。
    // 数据来源是文件而不是管道，因此父进程先退出也不会给子进程留下断掉的句柄。
    private static async Task FollowLogAsync(Process process, string logPath, BoundedTextTail? tail)
    {
        try
        {
            await using var file = await OpenLogAsync(logPath).ConfigureAwait(false);
            using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            var buffer = new char[4096];
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
                if (read > 0)
                {
                    tail?.Append(buffer.AsSpan(0, read));
                    continue;
                }

                // EOF：进程已退出就确实没内容了；否则是还没写，等一会儿再看。
                if (process.HasExited)
                    return;
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // 文件被外部清理 / 进程对象提前失效：诊断信息缺失不影响服务本身。
        }
        finally
        {
            try { process.Dispose(); } catch (InvalidOperationException) { /* 已释放 */ }
            try { File.Delete(logPath); } catch (IOException) { /* 外部仍持有：交由 %TEMP% 清理 */ }
        }
    }

    // 日志文件由 cmd 在被拉起的进程里创建，父进程这边可能先到一步：短暂重试。
    private static async Task<FileStream> OpenLogAsync(string logPath)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(logPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
            }
            catch (FileNotFoundException) when (attempt < 50)
            {
                await Task.Delay(20).ConfigureAwait(false);
            }
        }
    }

    // 不阻塞地观察任务异常（取消路径下读任务可能随进程释放而失败，避免未观察任务异常噪声）。
    private static void ObserveQuietly(Task task)
        => _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
