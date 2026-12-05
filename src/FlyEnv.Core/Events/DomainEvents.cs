using FlyEnv.Core.Monitoring;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.Platform;

namespace FlyEnv.Core.Events;

/// <summary>
/// 服务运行状态（开发文档 C7 / A3 生命周期）。
/// </summary>
public enum ServiceRunState
{
    /// <summary>未知。</summary>
    Unknown,

    /// <summary>启动中。</summary>
    Starting,

    /// <summary>运行中。</summary>
    Running,

    /// <summary>停止中。</summary>
    Stopping,

    /// <summary>已停止。</summary>
    Stopped,

    /// <summary>崩溃。</summary>
    Crashed,

    /// <summary>已接管（外部已运行进程 Adopt）。</summary>
    Adopted,

    /// <summary>
    /// 已暂停（进程仍在，但被操作系统挂起、不再调度）。
    ///
    /// 与 <see cref="Stopped"/> 的区别是**事实层面**的，不是措辞：Stopped 的进程已不存在，
    /// 端口已释放；Paused 的进程还在（PID 不变、内存状态完整），只是不再获得 CPU。
    /// 因此暂停期间监听端口仍被占住，且绝不能被当成「已停止」去重新拉起——
    /// 那会撞端口，也会让「恢复」变成对着一个已经死掉的 PID 发信号。
    /// </summary>
    Paused,
}

/// <summary>
/// 扩展运行状态（开发文档 C7 / X2 扩展 SDK）。
/// </summary>
public enum ExtensionState
{
    /// <summary>加载中。</summary>
    Loading,

    /// <summary>已加载。</summary>
    Loaded,

    /// <summary>启用中。</summary>
    Enabling,

    /// <summary>已启用。</summary>
    Enabled,

    /// <summary>禁用中。</summary>
    Disabling,

    /// <summary>已禁用。</summary>
    Disabled,

    /// <summary>失败。</summary>
    Failed,

    /// <summary>已卸载。</summary>
    Unloaded,
}

/// <summary>
/// 领域事件基类（开发文档 C7）。
/// 所有领域事件携带版本号（消费方去重）与时间戳。
/// </summary>
public abstract record DomainEvent
{
    /// <summary>事件版本号（快照广播去重用）。</summary>
    public ulong Version { get; init; }

    /// <summary>发生时间（UTC）。</summary>
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>服务状态变更事件（开发文档 C7）。</summary>
public sealed record ServiceStatusChanged : DomainEvent
{
    /// <summary>模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>新运行状态。</summary>
    public ServiceRunState State { get; init; }
}

/// <summary>配置变更事件（开发文档 C7 / A4 快照中心广播）。</summary>
public sealed record ConfigChanged : DomainEvent
{
    /// <summary>关联模块（null=全局配置）。</summary>
    public ModuleFlag? Flag { get; init; }

    /// <summary>配置作用域（如 "paths"/"module:nginx"）。</summary>
    public string Scope { get; init; } = string.Empty;
}

/// <summary>环境快照变更事件（开发文档 C7 / A4 ComposeEnv）。</summary>
public sealed record EnvSnapshotChanged : DomainEvent
{
    /// <summary>环境作用域（如 "global"/"module:php"）。</summary>
    public string Scope { get; init; } = string.Empty;
}

/// <summary>资产包替换完成事件（开发文档 C7 / A8 L1 原子替换广播）。</summary>
public sealed record AssetReplaced : DomainEvent
{
    /// <summary>资产类别名（languagePack/theme/declarativeManifest）。</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>替换后的目标目录（消费方按需重载资产）。</summary>
    public string TargetDir { get; init; } = string.Empty;
}

/// <summary>扩展状态变更事件（开发文档 C7 / X2）。</summary>
public sealed record ExtensionStateChanged : DomainEvent
{
    /// <summary>扩展标识。</summary>
    public string ExtensionId { get; init; } = string.Empty;

    /// <summary>新状态。</summary>
    public ExtensionState State { get; init; }
}

/// <summary>服务告警事件（开发文档 C7 / A7+A12）。</summary>
public sealed record ServiceAlerted : DomainEvent
{
    /// <summary>模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>告警键。</summary>
    public string AlertKey { get; init; } = string.Empty;

    /// <summary>严重级别。</summary>
    public HealthStatus Severity { get; init; }

    /// <summary>机器可读明细（如 "ports=3306,occupierPid=1234"；禁敏感信息，A12 处置链路用）。</summary>
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// 本地通知事件（A16 包流程 / 生命周期收尾的「告知用户」通道）。
///
/// 存在理由：安装完成、启动失败这类结果只写日志等于没告诉用户——日志默认没人看。
/// 通知做成**事件 + 本地落盘**两路（见 IUserNotifier）：事件给 UI 弹提示，
/// 落盘给「重启后还能查」与「无 UI 场景（CLI/无人值守）也能验收」。
/// </summary>
public sealed record UserNotified : DomainEvent
{
    /// <summary>通知级别（决定 UI 配色与是否需要用户介入）。</summary>
    public NotificationLevel Level { get; init; }

    /// <summary>标题（短句，如「安装完成」）。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>正文（含模块名/版本/失败原因等上下文）。</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>关联模块（可空：路径变更等全局通知没有单一归属模块）。</summary>
    public ModuleFlag? Flag { get; init; }

    /// <summary>去重/归类用的稳定键（如 "pkg.installed:nginx:1.28.3"）。</summary>
    public string Key { get; init; } = string.Empty;
}
