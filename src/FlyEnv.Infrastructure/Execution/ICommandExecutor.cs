using FlyEnv.Core.Errors;

namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 命令执行选项（I1 / 编程规范 §9 安全）。
/// </summary>
public sealed record CommandExecutionOptions
{
    /// <summary>软超时（秒）：超过则触发树杀并标记 TimedOut。</summary>
    public int SoftTimeoutSeconds { get; init; } = 30;

    /// <summary>硬杀宽限（秒）：树杀后等待进程退出的最长时间。</summary>
    public int HardKillGraceSeconds { get; init; } = 5;

    /// <summary>最大并发执行数（经后台任务登记限流）。</summary>
    public int MaxConcurrent { get; init; } = 64;
}

/// <summary>
/// 命令请求（I1）。
/// 外部命令一律以参数数组形式传递（ArgumentList），禁止 shell 字符串拼接（FLY-RED-4）。
/// </summary>
public sealed record CommandRequest
{
    /// <summary>可执行文件全路径或 PATH 内命令名。</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>参数数组（逐项加入 ArgumentList，绝不拼接为单字符串）。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    /// <summary>工作目录（null=沿用宿主）。</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>附加环境变量。</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>是否使用 shell 执行（默认 false；true 仅限白名单场景且经 Helper）。</summary>
    public bool UseShellExecute { get; init; }

    /// <summary>
    /// 本次请求的软超时（秒；null=用 <see cref="CommandExecutionOptions.SoftTimeoutSeconds"/>）。
    /// 存在理由：默认 30s 适合探活/版本探测，但 MySQL 的 <c>--initialize-insecure</c>
    /// 在慢盘上要几十秒，用默认值会被误判为超时并树杀（实测 8.0.46 首次初始化约 8~20s，
    /// 但预分配表空间受磁盘影响可达数倍）。
    /// </summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>
    /// 子进程 stderr 的尾巴收集器（null=只排空不保留）。
    /// </summary>
    /// <remarks>
    /// 只对 <see cref="ICommandExecutor.SpawnTreeAsync"/> 有意义：常驻服务的 stderr 由排空任务消费，
    /// 不给收集器就等于读完即丢。而失败恰恰发生在「进程起来又立刻退出」这种时候，
    /// 子进程自己那几行（nginx 的 <c>[emerg]</c>、mysqld 的 <c>Aborting</c>）是唯一可信的原因来源。
    /// <para>
    /// 生命周期：调用方负责持有并在需要时读取；排空任务在子进程退出后停止写入。
    /// </para>
    /// </remarks>
    public BoundedTextTail? StderrTail { get; init; }
}

/// <summary>
/// 命令执行结果（I1）。
/// </summary>
public sealed record CommandResult
{
    /// <summary>退出码（进程未能启动时为 -1；被超时树杀时为该进程的实际退出码）。</summary>
    public int ExitCode { get; init; }

    /// <summary>标准输出（截断至安全长度）。</summary>
    public string StandardOutput { get; init; } = string.Empty;

    /// <summary>标准错误（截断至安全长度）。</summary>
    public string StandardError { get; init; } = string.Empty;

    /// <summary>是否因超时被强杀。</summary>
    public bool TimedOut { get; init; }
}

/// <summary>
/// 进程信息（I1 / SearchProcesses）。
/// </summary>
public sealed record ProcessInfo
{
    /// <summary>进程标识。</summary>
    public int Pid { get; init; }

    /// <summary>进程名。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>父进程标识（可能为 null）。</summary>
    public int? ParentPid { get; init; }
}

/// <summary>
/// 命令执行契约（开发文档 I1 / 架构 §12）。
/// 统一封装进程启停、树杀、进程检索；平台差异经内部 ProcessTreeHelper 处理。
/// </summary>
public interface ICommandExecutor
{
    /// <summary>同步执行命令并捕获输出（带超时与树杀）。</summary>
    /// <param name="request">命令请求。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>执行结果。</returns>
    Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct);

    /// <summary>拉起进程树（不等待退出），返回根进程 PID。</summary>
    /// <param name="request">命令请求。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>根进程 PID。</returns>
    Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct);

    /// <summary>杀死进程树（含子进程）。</summary>
    /// <param name="pid">根进程 PID。</param>
    /// <param name="ct">取消令牌。</param>
    Task KillTreeAsync(int pid, CancellationToken ct);

    /// <summary>按名称检索进程（诊断/对账用）。</summary>
    /// <param name="nameFilter">名称包含过滤（不区分大小写，空=全部）。</param>
    /// <returns>进程列表。</returns>
    IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter);

    /// <summary>
    /// 进程存活判定（FUNC-01 启动存活自检 / 运行中退出监视共用）。
    /// 返回 false 的情形：进程不存在、已退出、pid 非法（≤0）。
    /// PID 复用窗口极小，与对账器同款取舍（不再二次校验启动时间）。
    /// </summary>
    /// <param name="pid">进程 PID。</param>
    /// <returns>true=进程当前存活。</returns>
    bool IsProcessAlive(int pid);

    /// <summary>
    /// 等待根进程退出（服务退出监视用）。
    /// 进程已退出/不存在时立即返回；ct 取消时抛 OperationCanceledException。
    /// 注意：假定服务以「根进程驻留」方式运行（前台常驻）；
    /// daemonize（父进程先退）的服务须经 startTemplate=detach 另行管理，不适用本方法。
    /// </summary>
    /// <param name="pid">根进程 PID（SpawnTreeAsync 返回值）。</param>
    /// <param name="ct">取消令牌（取消=放弃监视，不抛错由调用方处理）。</param>
    /// <returns>进程退出时完成。</returns>
    Task WaitForExitAsync(int pid, CancellationToken ct);
}
