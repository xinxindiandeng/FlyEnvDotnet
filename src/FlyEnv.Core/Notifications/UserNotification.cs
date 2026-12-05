using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Core.Notifications;

/// <summary>
/// 通知级别（决定 UI 配色与「是否需要用户介入」）。
/// </summary>
public enum NotificationLevel
{
    /// <summary>信息（无需介入，如「已开始下载」）。</summary>
    Info,

    /// <summary>成功（操作达成，如「安装完成」）。</summary>
    Success,

    /// <summary>警告（达成但需注意，如「校验跳过」）。</summary>
    Warning,

    /// <summary>错误（操作失败，需要用户处理）。</summary>
    Error,
}

/// <summary>
/// 一条本地通知（不可变快照）。
///
/// 设计取舍：通知不是「日志的别名」。日志面向排查（高频、可丢弃、按级别过滤），
/// 通知面向人（低频、必须有去重键、必须能跨重启查到「上次装的是什么」）。
/// 所以这里带 <see cref="Key"/>：同一次安装重复触发时消费方可按键去重，
/// 而不是给用户弹两条一模一样的「安装完成」。
/// </summary>
public sealed record UserNotification
{
    /// <summary>通知级别。</summary>
    public NotificationLevel Level { get; init; } = NotificationLevel.Info;

    /// <summary>标题（短句）。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>正文（含上下文：模块、版本、失败原因）。</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>关联模块（可空）。</summary>
    public ModuleFlag? Flag { get; init; }

    /// <summary>稳定去重键（如 "pkg.installed:nginx:1.28.3"）。</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>发生时间（UTC）。</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}
