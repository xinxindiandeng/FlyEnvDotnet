namespace FlyEnv.Application.Logging;

/// <summary>
/// 审计类别（开发文档 A9 / 横切约定 §4）。
/// 六类必须写审计的特权/写操作：特权、MCP 写、Watchdog、扩展装卸、配置热更、凭据访问。
/// </summary>
public enum AuditCategory
{
    /// <summary>特权操作（Helper 提权）。</summary>
    Privilege,

    /// <summary>MCP 写操作。</summary>
    McpWrite,

    /// <summary>看门狗动作（重启/停止）。</summary>
    Watchdog,

    /// <summary>扩展装卸。</summary>
    ExtensionLoad,

    /// <summary>配置热更。</summary>
    ConfigHotReload,

    /// <summary>凭据访问。</summary>
    CredentialAccess,

    /// <summary>更新编排（A8 滚动更新/回滚，P5）。</summary>
    Update,
}

/// <summary>
/// 审计事件（开发文档 A9）。
/// 结构化、含追踪号；敏感字段经脱敏（LoggingBootstrapper.Desensitize）后再落盘。
/// </summary>
public sealed record AuditEvent
{
    /// <summary>审计类别。</summary>
    public AuditCategory Category { get; init; }

    /// <summary>动作名（如 "WriteHosts"）。</summary>
    public string Action { get; init; } = string.Empty;

    /// <summary>详细（已脱敏）。</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>关联模块名（如 "mysql"；非模块场景留空——站点/系统级审计）。</summary>
    public string Module { get; init; } = string.Empty;

    /// <summary>追踪号（来自 OperationContext.TraceId）。</summary>
    public string TraceId { get; init; } = string.Empty;

    /// <summary>发生时间（UTC）。</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 审计查询过滤（开发文档 A9 / P4 步骤 5 审计查看页）。
/// 全部条件为「与」关系；null/空 = 不过滤。
/// </summary>
public sealed record AuditQueryFilter
{
    /// <summary>类别过滤（null=全部）。</summary>
    public AuditCategory? Category { get; init; }

    /// <summary>模块名过滤（null/空=全部）。</summary>
    public string? Module { get; init; }

    /// <summary>回看窗口（null=不限时间；按 At 过滤）。</summary>
    public TimeSpan? Lookback { get; init; }

    /// <summary>最大返回条数（默认 200；最新在前截断）。</summary>
    public int MaxEntries { get; init; } = 200;
}
