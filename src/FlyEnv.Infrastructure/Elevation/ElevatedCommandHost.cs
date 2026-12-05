using System.Diagnostics;
using System.Globalization;
using System.Text;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Infrastructure.Elevation;

/// <summary>
/// 提权子进程（helper）侧的执行器：在**已提权**的进程里按请求执行目标命令并回写结果。
/// </summary>
/// <remarks>
/// 职责边界刻意收窄到三件事：**校验请求 → 执行 → 写结果**。不读配置、不启动 UI、不联网。
/// <para>
/// **为什么不是通用的"任意命令执行器"**：这条通道的授权来自用户在 UAC 对话框上的显式同意，
/// 对象是用户自己在本机 UI 里定义的模块命令；它不常驻、不对外监听、不接受远程投递。
/// 第三方扩展的特权需求仍必须走 <c>FlyEnv.Helper</c> 的白名单代理（架构 §15），两者不可混用。
/// </para>
/// <para>
/// **输出截断**：与 <c>CommandExecutionService</c> 同一口径（64 KiB），避免提权进程把巨量输出
/// 写进结果文件后撑爆主进程内存。
/// </para>
/// </remarks>
public static class ElevatedCommandHost
{
    /// <summary>输出截断上限（字符）。</summary>
    private const int MaxOutputChars = 64 * 1024;

    /// <summary>spawn 模式下 helper 退出前等待子进程稳定的时长（毫秒）。</summary>
    private const int SpawnSettleMs = 150;

    /// <summary>
    /// 执行一次提权请求（helper 入口）。
    /// </summary>
    /// <param name="workDir">请求所在目录（request.json / result.json / token 都在这里）。</param>
    /// <param name="token">命令行传入的一次性令牌（与目录内 token 文件、请求内 token 三者必须一致）。</param>
    /// <returns>进程退出码（0=请求被执行完，非 0=被拒绝或失败）。</returns>
    public static async Task<int> RunAsync(string workDir, string token)
    {
        var requestPath = Path.Combine(workDir, ElevationProtocol.RequestFileName);
        var resultPath = Path.Combine(workDir, ElevationProtocol.ResultFileName);

        ElevationRequest? request;
        try
        {
            request = ElevationProtocol.ReadRequest(requestPath);
        }
        catch (Exception ex)
        {
            // 请求本身不可读：没有可信内容可回写，只能靠退出码 + stderr 表达。
            Console.Error.WriteLine(InfrastructureStrings.ElevationHostFailed(ex.Message));
            return 2;
        }

        if (request is null)
        {
            Console.Error.WriteLine(InfrastructureStrings.ElevationHostFailed(ElevationProtocol.RequestFileName + " missing"));
            return 2;
        }

        if (!TokenMatches(workDir, request.Token, token))
        {
            WriteResult(resultPath, new ElevationResult { ExitCode = -1, Error = InfrastructureStrings.ElevationTokenMismatch });
            Console.Error.WriteLine(InfrastructureStrings.ElevationTokenMismatch);
            return 3;
        }

        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            WriteResult(resultPath, new ElevationResult
            {
                ExitCode = -1,
                Error = InfrastructureStrings.ElevationHostFailed("file name empty"),
            });
            return 4;
        }

        // 环境变量注入面检查（LD_PRELOAD 一族）：令牌校验通过只证明"请求是我们发的"，
        // 不证明"请求内容是安全的"——helper 以管理员身份执行，这里必须自己再挡一道。
        var envDenied = ElevationProtocol.ValidateEnvironment(request.Environment);
        if (envDenied is not null)
        {
            WriteResult(resultPath, new ElevationResult { ExitCode = -1, Error = envDenied });
            Console.Error.WriteLine(envDenied);
            return 6;
        }

        try
        {
            var result = request.Mode.Equals("spawn", StringComparison.OrdinalIgnoreCase)
                ? await SpawnAsync(request).ConfigureAwait(false)
                : await RunOnceAsync(request).ConfigureAwait(false);
            WriteResult(resultPath, result);
            return 0;
        }
        catch (Exception ex)
        {
            var failed = new ElevationResult
            {
                ExitCode = -1,
                Error = InfrastructureStrings.ElevationHostFailed(ex.Message),
            };
            WriteResult(resultPath, failed);
            Console.Error.WriteLine(failed.Error);
            return 5;
        }
    }

    // 令牌三重比对：目录内 token 文件（主进程写）== 请求体 token == 命令行参数 token。
    // 三者一致才执行——只有同机、能写这个目录、又拿到命令行参数的进程才可能凑齐。
    private static bool TokenMatches(string workDir, string requestToken, string argumentToken)
    {
        if (string.IsNullOrWhiteSpace(requestToken) || string.IsNullOrWhiteSpace(argumentToken))
            return false;
        var tokenPath = Path.Combine(workDir, ElevationProtocol.TokenFileName);
        if (!File.Exists(tokenPath))
            return false;
        var fileToken = File.ReadAllText(tokenPath).Trim();
        return FixedEquals(fileToken, requestToken) && FixedEquals(requestToken, argumentToken);
    }

    // 常量时间比较（与 FlyEnv.Helper 同一做法，避免计时侧信道）。
    private static bool FixedEquals(string a, string b)
    {
        var ba = System.Text.Encoding.UTF8.GetBytes(a);
        var bb = System.Text.Encoding.UTF8.GetBytes(b);
        if (ba.Length != bb.Length)
            return false;
        var diff = 0;
        for (var i = 0; i < ba.Length; i++)
            diff |= ba[i] ^ bb[i];
        return diff == 0;
    }

    // 一次性执行：等退出并捕获 stdout/stderr（ArgumentList，不经 shell）。
    private static async Task<ElevationResult> RunOnceAsync(ElevationRequest request)
    {
        using var process = new Process { StartInfo = BuildStartInfo(request, redirect: true), EnableRaisingEvents = true };
        if (!process.Start())
        {
            return new ElevationResult
            {
                ExitCode = -1,
                Error = InfrastructureStrings.ElevationHostFailed("process did not start"),
            };
        }

        // 读流与等待必须并行：先等退出再读流时，输出超过管道缓冲（Windows 默认 4 KiB，
        // 实测约 6.5 KB 起阻塞）会让子进程写阻塞、永不退出，只能等超时树杀。
        // 读法有上限：只保留前 MaxOutputChars，其余读出丢弃（排空管道 + 不吃内存）。
        var stdoutTask = ReadCappedAsync(process.StandardOutput);
        var stderrTask = ReadCappedAsync(process.StandardError);

        var timedOut = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, request.TimeoutSeconds)));
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            // 超时：按 PID 杀树（复用既有能力，不另写进程管理）。
            await ProcessTreeHelper.KillTreeAsync(process.Id, CancellationToken.None).ConfigureAwait(false);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        var (stdout, stdoutTruncated) = await stdoutTask.ConfigureAwait(false);
        var (stderr, stderrTruncated) = await stderrTask.ConfigureAwait(false);
        if (stdoutTruncated)
            stdout = string.Concat(stdout, Environment.NewLine, InfrastructureStrings.ElevationOutputTruncated);
        if (stderrTruncated)
            stderr = string.Concat(stderr, Environment.NewLine, InfrastructureStrings.ElevationOutputTruncated);

        return new ElevationResult
        {
            ExitCode = timedOut ? -1 : process.ExitCode,
            StandardOutput = stdout,
            StandardError = timedOut
                ? string.Concat(stderr, Environment.NewLine, InfrastructureStrings.ElevationTimeout(request.TimeoutSeconds))
                : stderr,
            TimedOut = timedOut,
        };
    }

    // 受管服务：只回传 PID，不等退出。刻意不绑 Job Object——
    // 绑了的话 helper 退出即触发 KILL_ON_JOB_CLOSE，服务会被连带杀掉。
    private static async Task<ElevationResult> SpawnAsync(ElevationRequest request)
    {
        using var process = new Process { StartInfo = BuildStartInfo(request, redirect: false), EnableRaisingEvents = true };
        if (!process.Start())
        {
            return new ElevationResult
            {
                ExitCode = -1,
                Error = InfrastructureStrings.ElevationHostFailed("process did not start"),
            };
        }

        var pid = process.Id;
        // 给子进程一点时间完成 loader 初始化，避免主进程立刻探活误判"没起来"。
        await Task.Delay(SpawnSettleMs).ConfigureAwait(false);
        return new ElevationResult { ExitCode = 0, Pid = pid };
    }

    private static ProcessStartInfo BuildStartInfo(ElevationRequest request, bool redirect)
    {
        var psi = new ProcessStartInfo
        {
            FileName = request.FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
        };
        foreach (var arg in request.Arguments)
            psi.ArgumentList.Add(arg);
        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
            psi.WorkingDirectory = request.WorkingDirectory;
        foreach (var (key, value) in request.Environment)
            psi.Environment[key] = value;
        return psi;
    }

    // 写结果：失败不能让 helper 静默退出（主进程会等到超时），所以退化为 stderr 提示。
    private static void WriteResult(string path, ElevationResult result)
    {
        try
        {
            ElevationProtocol.WriteResult(path, result);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(InfrastructureStrings.ElevationHostFailed(
                string.Format(CultureInfo.CurrentCulture, "write result failed: {0}", ex.Message)));
        }
    }

    // 读取流直到 EOF，但只保留前 MaxOutputChars 个字符；返回是否发生截断。
    private static async Task<(string Text, bool Truncated)> ReadCappedAsync(StreamReader reader)
    {
        var builder = new StringBuilder(Math.Min(MaxOutputChars, 8 * 1024));
        var buffer = new char[8 * 1024];
        var truncated = false;
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0)
                break;

            if (builder.Length >= MaxOutputChars)
            {
                truncated = true;
                continue; // 继续读，排空管道（否则子进程写阻塞）。
            }

            var take = Math.Min(read, MaxOutputChars - builder.Length);
            builder.Append(buffer, 0, take);
            if (take < read)
                truncated = true;
        }

        return (builder.ToString(), truncated);
    }
}
