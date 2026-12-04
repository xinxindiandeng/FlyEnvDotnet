using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Application.Execution;
using FlyEnv.Application.Logging;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Application.CustomerModules;

/// <summary>服务启动结果（<see cref="Pid"/> = 0 表示失败）。</summary>
public sealed record CustomerModuleStartResult
{
    /// <summary>进程标识（0=未启动）。</summary>
    public int Pid { get; init; }

    /// <summary>失败原因（成功时为空）。</summary>
    public string Error { get; init; } = string.Empty;

    /// <summary>是否已启动。</summary>
    public bool Started => Pid > 0;
}

/// <summary>
/// 自定义模块运行时：一次性执行（捕获输出）与受管服务启停（不等待退出、按 PID 杀树）。
/// 复用 <see cref="ICommandExecutor"/> 现有能力（P12 复用优先），不另建进程管理平行实现。
/// </summary>
public sealed class CustomerModuleRuntime
{
    private readonly ICommandExecutor _executor;
    private readonly IElevationService? _elevation;
    private readonly IAuditSink? _audit;

    // 本进程内已知的运行中 PID（键=模块/执行项）；跨重启靠 pidPath 落盘兜底。
    private readonly ConcurrentDictionary<string, int> _pids = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>构造运行时。</summary>
    /// <param name="executor">命令执行器（组合根注入）。</param>
    /// <param name="elevation">提权服务（null=不支持提权，isSudo 项会给出可读错误）。</param>
    /// <param name="audit">审计 sink（null=不记审计；提权属 A9 六类必须留痕的操作之一）。</param>
    public CustomerModuleRuntime(ICommandExecutor executor, IElevationService? elevation = null, IAuditSink? audit = null)
    {
        _executor = executor;
        _elevation = elevation;
        _audit = audit;
    }

    /// <summary>当前进程是否已具备管理员权限（供界面显示"执行时会弹 UAC"与否）。</summary>
    public bool IsElevated => _elevation?.Status == ElevationStatus.Elevated;

    /// <summary>提权能力状态（界面据此决定「以管理员重启」入口是否可见）。</summary>
    public ElevationStatus ElevationStatus => _elevation?.Status ?? ElevationStatus.Unsupported;

    /// <summary>以管理员身份重启应用（降级路径；true=已拉起提权实例，调用方应尽快退出本实例）。</summary>
    /// <returns>true=已拉起；false=未拉起（已提权/不支持/用户取消）。</returns>
    public bool TryRestartElevated() => _elevation?.TryRestartElevated() ?? false;

    /// <summary>一次性执行（等待退出并捕获输出）。</summary>
    /// <param name="item">执行项。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>执行结果（构建失败时 ExitCode=-1，原因在 StandardError）。</returns>
    /// <remarks>
    /// isSudo 分支：已提权→直接执行（不白弹 UAC）；未提权→经 <see cref="IElevationService"/>；
    /// 平台不支持→明确错误。**不允许**在 isSudo=true 时静默降级为普通权限执行——
    /// 那正是修复前"勾了没用、失败也无从判断"的根源。
    /// </remarks>
    public async Task<CommandResult> RunOnceAsync(CustomerModuleExecItemDefinition item, CancellationToken ct)
    {
        if (!TryBuildRequest(item, out var request, out var error))
            return new CommandResult { ExitCode = -1, StandardError = error };

        if (item.IsSudo)
        {
            var status = _elevation?.Status ?? ElevationStatus.Unsupported;
            if (status == ElevationStatus.Unsupported)
                return new CommandResult { ExitCode = -1, StandardError = InfrastructureStrings.ElevationUnsupported };
            if (status == ElevationStatus.NotElevated)
            {
                var elevated = await _elevation!.RunElevatedAsync(request, ct).ConfigureAwait(false);
                // 特权操作必须留痕（A9 六类之一）：命令、退出码、是否被 UAC 取消。
                await AuditAsync(
                    "RunElevated",
                    item,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "cmd={0} exit={1} canceled={2}",
                        DescribeCommand(item), elevated.Outcome.ExitCode, elevated.Canceled)).ConfigureAwait(false);
                return elevated.Outcome;
            }
            // Elevated：落到下方常规执行（已是管理员，无需再提权）。
        }

        return await _executor.RunAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>启动受管服务（不等待退出；互斥模式下先停同模块其他项）。</summary>
    /// <param name="module">所属模块。</param>
    /// <param name="item">执行项。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>启动结果。</returns>
    public async Task<CustomerModuleStartResult> StartServiceAsync(
        CustomerModuleDefinition module,
        CustomerModuleExecItemDefinition item,
        CancellationToken ct)
    {
        if (!TryBuildRequest(item, out var request, out var error))
            return new CustomerModuleStartResult { Error = error };

        if (module.IsOnlyRunOne)
            await StopOthersAsync(module, item, ct).ConfigureAwait(false);

        try
        {
            var started = await StartProcessAsync(item, request, ct).ConfigureAwait(false);
            if (started.Pid <= 0)
                return new CustomerModuleStartResult { Error = started.Error };

            _pids[Key(module, item)] = started.Pid;
            WritePidFile(item, started.Pid);
            return new CustomerModuleStartResult { Pid = started.Pid };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CustomerModuleStartResult
            {
                Error = string.Format(CultureInfo.InvariantCulture, "{0}: {1}", ex.GetType().Name, ex.Message),
            };
        }
    }

    /// <summary>停止受管服务（按 PID 杀进程树）。</summary>
    /// <param name="module">所属模块。</param>
    /// <param name="item">执行项。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>true=已处理（进程本就不存在也算成功）。</returns>
    public async Task<bool> StopServiceAsync(
        CustomerModuleDefinition module,
        CustomerModuleExecItemDefinition item,
        CancellationToken ct)
    {
        var key = Key(module, item);
        var pid = _pids.TryGetValue(key, out var known) ? known : ReadPidFile(item);
        if (pid <= 0)
        {
            _pids.TryRemove(key, out _);
            return true;
        }

        await _executor.KillTreeAsync(pid, ct).ConfigureAwait(false);
        _pids.TryRemove(key, out _);
        DeletePidFile(item);
        return true;
    }

    /// <summary>运行态判定（本进程记录优先，其次 PID 文件；再做存活校验）。</summary>
    /// <param name="module">所属模块。</param>
    /// <param name="item">执行项。</param>
    /// <returns>true=存活。</returns>
    public bool IsRunning(CustomerModuleDefinition module, CustomerModuleExecItemDefinition item)
    {
        var key = Key(module, item);
        var pid = _pids.TryGetValue(key, out var known) ? known : ReadPidFile(item);
        return pid > 0 && _executor.IsProcessAlive(pid);
    }

    /// <summary>当前 PID（0=未运行）。</summary>
    /// <param name="module">所属模块。</param>
    /// <param name="item">执行项。</param>
    /// <returns>PID 或 0。</returns>
    public int CurrentPid(CustomerModuleDefinition module, CustomerModuleExecItemDefinition item)
    {
        var key = Key(module, item);
        var pid = _pids.TryGetValue(key, out var known) ? known : ReadPidFile(item);
        return pid > 0 && _executor.IsProcessAlive(pid) ? pid : 0;
    }

    // 启动受管进程（isSudo 分支）：
    // - 未勾选 / 已是管理员 → 当前权限直接拉起；
    // - 未提权 → 经提权通道（helper 起进程后立刻回传 PID 再退出，主进程按 PID 杀树）；
    // - 平台不支持 → 返回可读错误，绝不静默降级为普通权限（否则用户会以为提权生效了）。
    private async Task<(int Pid, string Error)> StartProcessAsync(
        CustomerModuleExecItemDefinition item,
        CommandRequest request,
        CancellationToken ct)
    {
        if (!item.IsSudo)
            return (await _executor.SpawnTreeAsync(request, ct).ConfigureAwait(false), string.Empty);

        var status = _elevation?.Status ?? ElevationStatus.Unsupported;
        if (status == ElevationStatus.Elevated)
            return (await _executor.SpawnTreeAsync(request, ct).ConfigureAwait(false), string.Empty);
        if (status == ElevationStatus.Unsupported)
            return (0, InfrastructureStrings.ElevationUnsupported);

        var elevated = await _elevation!.SpawnElevatedAsync(request, ct).ConfigureAwait(false);
        await AuditAsync(
            "SpawnElevated",
            item,
            string.Format(
                CultureInfo.InvariantCulture,
                "cmd={0} pid={1}",
                DescribeCommand(item), elevated.Pid)).ConfigureAwait(false);
        return elevated.Pid > 0
            ? (elevated.Pid, string.Empty)
            : (0, elevated.Outcome.StandardError);
    }

    // 审计留痕：只记「走了提权通道」的动作，普通执行不记（否则审计被高频噪声淹没）。
    // 失败不向调用方抛——审计写盘失败不该让命令本身失败；但也不能静默，
    // 故降级为 stderr 一行（LoggingBootstrapper 已脱敏 Detail）。
    private async Task AuditAsync(string action, CustomerModuleExecItemDefinition item, string detail)
    {
        if (_audit is null)
            return;
        try
        {
            await _audit.RecordAsync(new AuditEvent
            {
                Category = AuditCategory.Privilege,
                Action = action,
                Module = item.Id,
                Detail = detail,
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Console.Error.WriteLine("[customer-modules] 审计写入失败：" + ex.Message);
        }
    }

    // 命令摘要（审计用）：文件名 + 参数，不含环境变量与工作目录。
    private static string DescribeCommand(CustomerModuleExecItemDefinition item)
        => item.CommandType == CustomerCommandType.File ? item.CommandFile.Trim() : item.Command.Trim();

    // 互斥启动：停掉同模块的其余运行项。
    private async Task StopOthersAsync(CustomerModuleDefinition module, CustomerModuleExecItemDefinition current, CancellationToken ct)
    {
        foreach (var other in module.Items)
        {
            if (string.Equals(other.Id, current.Id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!other.IsService)
                continue;
            await StopServiceAsync(module, other, ct).ConfigureAwait(false);
        }
    }

    // 构建命令请求（FileName + 参数数组，绝不拼 shell 字符串）。
    private static bool TryBuildRequest(CustomerModuleExecItemDefinition item, out CommandRequest request, out string error)
    {
        request = new CommandRequest();
        error = string.Empty;

        if (item.CommandType == CustomerCommandType.File)
        {
            if (string.IsNullOrWhiteSpace(item.CommandFile))
            {
                error = "command file is empty";
                return false;
            }
            request = new CommandRequest { FileName = item.CommandFile.Trim() };
            return true;
        }

        var tokens = CustomerCommandLine.Split(item.Command);
        if (tokens.Count == 0)
        {
            error = "command is empty";
            return false;
        }

        request = new CommandRequest
        {
            FileName = tokens[0],
            Arguments = tokens.Skip(1).ToArray(),
        };
        return true;
    }

    private static string Key(CustomerModuleDefinition module, CustomerModuleExecItemDefinition item)
        => module.Id + "/" + item.Id;

    // PID 落盘（辅助件：失败不影响启动，仅记不到文件）。
    private static void WritePidFile(CustomerModuleExecItemDefinition item, int pid)
    {
        if (string.IsNullOrWhiteSpace(item.PidPath))
            return;
        try
        {
            var dir = Path.GetDirectoryName(item.PidPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(item.PidPath, pid.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception)
        {
            // 辅助信息，忽略（跨重启对账缺失，不影响本次运行）。
        }
    }

    private static int ReadPidFile(CustomerModuleExecItemDefinition item)
    {
        if (string.IsNullOrWhiteSpace(item.PidPath) || !File.Exists(item.PidPath))
            return 0;
        try
        {
            return int.TryParse(File.ReadAllText(item.PidPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)
                ? pid
                : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static void DeletePidFile(CustomerModuleExecItemDefinition item)
    {
        if (string.IsNullOrWhiteSpace(item.PidPath))
            return;
        try
        {
            if (File.Exists(item.PidPath))
                File.Delete(item.PidPath);
        }
        catch (Exception)
        {
            // 忽略（残留由对账器清理）。
        }
    }
}
