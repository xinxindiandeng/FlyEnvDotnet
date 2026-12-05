using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using FlyEnv.Infrastructure;
using FlyEnv.Infrastructure.Elevation;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Application.Execution;

/// <summary>
/// Windows 提权服务（isSudo 的真实实现）：以 <c>runas</c> 拉起**自身 exe** 作为一次性 helper，
/// 由它在已提权进程内执行目标命令并按文件回传结果。
/// </summary>
/// <remarks>
/// 关键取舍：
/// <list type="number">
/// <item>
/// **不自建常驻服务、不用 FlyEnv.Helper**：<c>FlyEnv.Helper</c> 是白名单冻结的特权微二进制
/// （只做 WriteHosts/WriteShimPath，架构 §15），把"用户自定义任意命令"塞进去等于把白名单代理
/// 变成万能提权器；而常驻提权服务会改变启动链（审计文档已裁决不引入）。一次性 helper 两者都避开。
/// </item>
/// <item>
/// **命令行只含路径与 token**：`UseShellExecute=true` 与 `ArgumentList` 互斥（.NET 会抛），
/// 因此这里必须拼一个字符串，但内容是我们自己生成的临时目录 + 十六进制 token，
/// **不含任何用户输入**——用户命令一律走 request.json 的 `arguments[]`。
/// </item>
/// <item>
/// **等待用轮询结果文件**：提权进程由 ShellExecute 拉起，拿不到 stdio 句柄；
/// 结果文件是唯一能跨"提权边界"回传数据的载体（demo 同思路，但本实现不含 bat/shell）。
/// </item>
/// </list>
/// </remarks>
public sealed class WindowsElevationService : IElevationService
{
    /// <summary>结果轮询间隔（毫秒）：足够短以免小命令白等，足够长以免空转。</summary>
    private const int PollIntervalMs = 100;

    /// <summary>主进程等待宽限（秒）：helper 自身还有执行超时，主进程必须等得更久。</summary>
    private const int HostGraceSeconds = 20;

    private readonly string _rootDir;
    private readonly string? _executablePath;
    private readonly Lock _gate = new();
    private ElevationStatus? _cachedStatus;

    /// <summary>构造提权服务。</summary>
    /// <param name="rootDir">请求工作目录根（默认 <c>%LOCALAPPDATA%\FlyEnv\elevation</c>）。</param>
    /// <param name="executablePath">要提权启动的可执行文件（默认当前进程 exe）。</param>
    public WindowsElevationService(string? rootDir = null, string? executablePath = null)
    {
        _rootDir = rootDir ?? Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
            "FlyEnv",
            "elevation");
        _executablePath = executablePath ?? System.Environment.ProcessPath;
    }

    /// <inheritdoc />
    public ElevationStatus Status
    {
        get
        {
            lock (_gate)
            {
                // 缓存：进程的提权状态在生命周期内不会变，每次点执行都查一次身份是浪费。
                return _cachedStatus ??= Detect();
            }
        }
    }

    /// <inheritdoc />
    public Task<ElevatedRunResult> RunElevatedAsync(CommandRequest request, CancellationToken ct)
        => ExecuteAsync(request, mode: "run", ct);

    /// <inheritdoc />
    public Task<ElevatedRunResult> SpawnElevatedAsync(CommandRequest request, CancellationToken ct)
        => ExecuteAsync(request, mode: "spawn", ct);

    /// <inheritdoc />
    /// <remarks>
    /// 以独立管道名拉起新实例：旧实例此刻仍持有默认管道，若新实例用同名会被单实例检查判为
    /// "重复启动"而直接退出（用户看到的就是"点了没反应"）。新实例起来后再由调用方退出旧实例。
    /// </remarks>
    public bool TryRestartElevated()
    {
        if (Status != ElevationStatus.NotElevated)
            return false;
        if (string.IsNullOrWhiteSpace(_executablePath) || !File.Exists(_executablePath))
            return false;

        var psi = new ProcessStartInfo
        {
            FileName = _executablePath,
            Arguments = "--pipe flyenv.desktop.elevated-" + Guid.NewGuid().ToString("N"),
            UseShellExecute = true,
            Verb = "runas",
        };
        try
        {
            return Process.Start(psi) is not null;
        }
        catch (Exception)
        {
            // 用户取消 UAC / 策略禁用：都按"未拉起"处理，界面继续给原提示。
            return false;
        }
    }

    private ElevationStatus Detect()
    {
        if (!OperatingSystem.IsWindows())
            return ElevationStatus.Unsupported;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator)
                ? ElevationStatus.Elevated
                : ElevationStatus.NotElevated;
        }
        catch (Exception)
        {
            // 身份查询失败（受限令牌/策略）：按"不可提权"处理，让上层给可读提示而不是崩。
            return ElevationStatus.Unsupported;
        }
    }

    private async Task<ElevatedRunResult> ExecuteAsync(CommandRequest request, string mode, CancellationToken ct)
    {
        // 防御：Status 已是 Elevated 时上层应直接执行（不该弹 UAC）。这里不抛，返回明确错误，
        // 避免一个调用顺序错误把整个页面打成异常。
        if (Status == ElevationStatus.Unsupported)
            return Failed(InfrastructureStrings.ElevationUnsupported);
        if (Status == ElevationStatus.Elevated)
            return Failed(InfrastructureStrings.ElevationHostFailed("already elevated"));

        if (string.IsNullOrWhiteSpace(_executablePath) || !File.Exists(_executablePath))
            return Failed(InfrastructureStrings.ElevationLaunchFailed("executable path unavailable"));

        var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var workDir = Path.Combine(_rootDir, token);
        try
        {
            // 目录 0700：这一层防的是"同机其他用户"——token 是提权请求的授权凭据，
            // 默认 umask 建出来的 0755 目录 + 0644 token 在 Linux 上等于公开。
            // （Windows 上 %LOCALAPPDATA% 已按用户隔离，SecureFile 在那边是空操作。）
            SecureFile.EnsurePrivateDirectory(workDir);
            var requestPath = Path.Combine(workDir, ElevationProtocol.RequestFileName);

            // 令牌先落盘（helper 会三方比对：文件 / 请求体 / 命令行参数）。文件本身 0600。
            SecureFile.WriteAllText(Path.Combine(workDir, ElevationProtocol.TokenFileName), token);
            ElevationProtocol.WriteRequest(requestPath, new ElevationRequest
            {
                Token = token,
                Mode = mode,
                FileName = request.FileName,
                Arguments = request.Arguments,
                WorkingDirectory = request.WorkingDirectory,
                Environment = request.Environment,
                TimeoutSeconds = Math.Max(1, _softTimeoutSeconds),
            });

            var start = TryStartHelper(workDir, token);
            if (!start.Started)
                return Failed(start.Error, canceled: start.Canceled);

            return await WaitForResultAsync(requestPath, workDir, start.Process!, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failed(InfrastructureStrings.ElevationLaunchFailed(ex.Message));
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    // 软超时来自执行选项的默认值（30s）；提权命令常涉及服务/安装，给到 120s 更实际。
    private const int _softTimeoutSeconds = 120;

    private (bool Started, bool Canceled, string Error, Process? Process) TryStartHelper(string workDir, string token)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _executablePath!,
            // 只拼我们生成的路径与十六进制 token，无用户输入（见类注释第 2 条）。
            Arguments = string.Format(
                CultureInfo.InvariantCulture,
                "--elevated-run \"{0}\" --token {1}",
                workDir,
                token),
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        try
        {
            var process = Process.Start(psi);
            if (process is null)
                return (false, false, InfrastructureStrings.ElevationLaunchFailed("process did not start"), null);
            return (true, false, string.Empty, process);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED：用户在 UAC 对话框点了"否"——这不是程序错误，是用户的决定。
            return (false, true, InfrastructureStrings.ElevationCanceled, null);
        }
        catch (Win32Exception ex)
        {
            return (false, false, InfrastructureStrings.ElevationLaunchFailed(ex.Message), null);
        }
    }

    private async Task<ElevatedRunResult> WaitForResultAsync(
        string requestPath, string workDir, Process helper, CancellationToken ct)
    {
        var resultPath = Path.Combine(workDir, ElevationProtocol.ResultFileName);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(_softTimeoutSeconds + HostGraceSeconds);

        try
        {
            while (DateTimeOffset.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();

                var result = TryReadResult(resultPath);
                if (result is not null)
                    return FromResult(result);

                // helper 已退出但没写结果：多半是启动期就失败（版本不匹配/参数被拒）。
                if (helper.HasExited)
                {
                    // 再读一次，避免"写结果与退出"之间的竞态。
                    var late = TryReadResult(resultPath);
                    if (late is not null)
                        return FromResult(late);
                    return Failed(InfrastructureStrings.ElevationHostFailed(
                        string.Format(CultureInfo.InvariantCulture, "helper exited with code {0}", helper.ExitCode)));
                }

                await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
            }

            return Failed(InfrastructureStrings.ElevationTimeout(_softTimeoutSeconds + HostGraceSeconds));
        }
        finally
        {
            TryKillHelper(helper);
            helper.Dispose();
        }
    }

    // 读结果：文件可能正在被 helper 写（虽然协议是先写 .tmp 再 rename，但读到损坏仍要容错）。
    private static ElevationResult? TryReadResult(string resultPath)
    {
        try
        {
            return ElevationProtocol.ReadResult(resultPath);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ElevatedRunResult FromResult(ElevationResult result) => new()
    {
        Pid = result.Pid,
        Outcome = new CommandResult
        {
            ExitCode = result.ExitCode,
            StandardOutput = result.StandardOutput,
            StandardError = string.IsNullOrEmpty(result.Error)
                ? result.StandardError
                : string.Concat(result.StandardError, System.Environment.NewLine, result.Error),
            TimedOut = result.TimedOut,
        },
    };

    private static ElevatedRunResult Failed(string error, bool canceled = false) => new()
    {
        Canceled = canceled,
        Outcome = new CommandResult { ExitCode = -1, StandardError = error },
    };

    // helper 若仍在跑（我们超时/取消），按 PID 收掉，避免留下一个空转的管理员进程。
    private static void TryKillHelper(Process helper)
    {
        try
        {
            if (!helper.HasExited)
                helper.Kill(entireProcessTree: false);
        }
        catch (Exception)
        {
            // 已退出/无权限：尽力而为，不影响结果语义。
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception)
        {
            // 删除失败只会留下一个含空请求的临时目录（无凭据），下次运行覆盖同名 token 不会发生。
        }
    }
}
