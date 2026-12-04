namespace FlyEnv.Core.Events;

/// <summary>
/// 包事件（P1/A16）。下载/校验/解压/安装状态广播，供 X4 实时刷新进度与状态。
/// </summary>
public sealed record PackageEvent : DomainEvent
{
    /// <summary>
    /// 事件种类：fetching / fetched / downloading / downloaded / extracting / installed / failed。
    /// </summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>包标识键（app/os/arch/libc/version）。</summary>
    public string IdentityKey { get; init; } = string.Empty;

    /// <summary>附带消息（如失败原因）。</summary>
    public string Message { get; init; } = string.Empty;
}
