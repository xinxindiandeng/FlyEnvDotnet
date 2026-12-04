namespace FlyEnv.Application.Cron;

/// <summary>一个定时任务（名称 + 命令行 + cron 表达式 + 最近一次执行结果）。</summary>
public sealed class CronTask
{
    /// <summary>任务标识（GUID 字符串）。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>显示名（空则取命令前 24 字）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>命令行（空白分隔 + 引号分组，经 <c>CustomerCommandLine.Split</c> 切分）。</summary>
    public string Command { get; set; } = string.Empty;

    /// <summary>cron 表达式（5 字段：分 时 日 月 周）。</summary>
    public string Schedule { get; set; } = "*/5 * * * *";

    /// <summary>是否启用（停用任务不参与调度）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>最近一次执行开始时间。</summary>
    public DateTimeOffset? LastRunAt { get; set; }

    /// <summary>最近一次退出码（null=从未执行或执行被跳过）。</summary>
    public int? LastExitCode { get; set; }

    /// <summary>最近一次失败原因（成功时为空）。</summary>
    public string? LastError { get; set; }

    /// <summary>下次计划执行时间（由调度器按表达式推算）。</summary>
    public DateTimeOffset? NextRunAt { get; set; }

    /// <summary>累计执行次数。</summary>
    public int RunCount { get; set; }

    /// <summary>浅拷贝（归一化时避免改到调用方实例）。</summary>
    /// <returns>副本。</returns>
    public CronTask Clone() => new()
    {
        Id = Id,
        Name = Name,
        Command = Command,
        Schedule = Schedule,
        Enabled = Enabled,
        LastRunAt = LastRunAt,
        LastExitCode = LastExitCode,
        LastError = LastError,
        NextRunAt = NextRunAt,
        RunCount = RunCount,
    };
}

/// <summary><c>cron-jobs.json</c> 根文档。</summary>
public sealed class CronDocument
{
    /// <summary>文件格式版本（演进用）。</summary>
    public int Version { get; set; } = 1;

    /// <summary>任务列表（按创建顺序）。</summary>
    public List<CronTask> Tasks { get; set; } = [];
}

/// <summary>单次执行结果（调度器 → 界面/测试）。</summary>
public sealed record CronRunResult
{
    /// <summary>是否真正执行（false=跳过：停用/重叠/表达式无效/任务不存在）。</summary>
    public bool Executed { get; init; }

    /// <summary>退出码（未执行时为 null）。</summary>
    public int? ExitCode { get; init; }

    /// <summary>跳过或失败原因（成功为空）。</summary>
    public string? Error { get; init; }

    /// <summary>标准输出（已截断，仅内存回传；落盘内容见日志文件）。</summary>
    public string StandardOutput { get; init; } = string.Empty;

    /// <summary>标准错误（已截断）。</summary>
    public string StandardError { get; init; } = string.Empty;
}
