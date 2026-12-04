using FlyEnv.Core.Monitoring;
using FlyEnv.Core.ModuleContracts;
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
