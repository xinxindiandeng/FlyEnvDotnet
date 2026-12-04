using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;

namespace FlyEnv.Ipc.Protocol;

/// <summary>
/// IPC 消息种类（开发文档 X1 / 协议包）。
/// 有限兼容窗口 + 废弃期由协议版本协商（ProtocolHello）保证。
/// </summary>
public enum MessageKind
{
    /// <summary>握手/版本协商。</summary>
    Hello,

    /// <summary>能力通告。</summary>
    Capability,

    /// <summary>执行请求（命令）。</summary>
    ExecRequest,

    /// <summary>执行日志行。</summary>
    ExecLog,

    /// <summary>执行成功（退出码）。</summary>
    ExecSuccess,

    /// <summary>执行错误。</summary>
    ExecError,

    /// <summary>初始快照（模块清单）。</summary>
    InitSnapshot,

    /// <summary>心跳。</summary>
    Heartbeat,

    /// <summary>领域事件广播。</summary>
    Event,

    /// <summary>宿主控制指令（drain/reload 等，由服务端发往 Worker）。</summary>
    Control,
}

/// <summary>
/// IPC 信封：与具体消息类型解耦，Body 为具体消息的 JSON 字符串（X1）。
/// 决策：用字符串 Body 承载具体消息 JSON，避免 JsonElement（AOT 不友好）。
/// </summary>
public sealed record IpcEnvelope
{
    /// <summary>消息种类。</summary>
    public MessageKind Kind { get; init; }

    /// <summary>具体消息的 JSON（按 Kind 用对应上下文反序列化）。</summary>
    public string Body { get; init; } = string.Empty;

    /// <summary>关联标识：请求/响应配对用（调用方生成，响应方原样回显）。</summary>
    public string CorrelationId { get; init; } = string.Empty;

    /// <summary>是否为响应（true=对 CallAsync 的应答；false=请求或单向流）。</summary>
    public bool Response { get; init; }
}

/// <summary>握手：版本协商（X1 / ProtocolHello）。</summary>
public sealed record ProtocolHello
{
    /// <summary>协议版本（默认当前实现版本）。</summary>
    public string Version { get; init; } = ProtocolCompatibility.Current;

    /// <summary>对端角色（desktop/modulehost/helper）。</summary>
    public string Role { get; init; } = string.Empty;

    /// <summary>一次性令牌（鉴权用）。</summary>
    public string Token { get; init; } = string.Empty;

    /// <summary>握手结果（服务端回填；true=接受，false=拒绝）。</summary>
    public bool Accepted { get; init; }
}

/// <summary>能力通告（X1 / CapabilityAdvertise）。</summary>
public sealed record CapabilityAdvertise
{
    /// <summary>支持的能力列表。</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();

    /// <summary>平台标识。</summary>
    public PlatformId Platform { get; init; }
}

/// <summary>初始快照：已注册模块清单（X1 / InitSnapshot）。</summary>
public sealed record InitSnapshot
{
    /// <summary>模块标识名列表。</summary>
    public IReadOnlyList<string> ModuleFlags { get; init; } = Array.Empty<string>();

    /// <summary>协议版本（默认当前实现版本）。</summary>
    public string Version { get; init; } = ProtocolCompatibility.Current;
}

/// <summary>执行请求：命令（X1 / ExecRequest）。</summary>
public sealed record ExecRequest
{
    /// <summary>请求标识。</summary>
    public string RequestId { get; init; } = string.Empty;

    /// <summary>可执行文件。</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>参数数组。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();
}

/// <summary>执行日志行（X1 / ExecLog）。</summary>
public sealed record ExecLog
{
    /// <summary>请求标识。</summary>
    public string RequestId { get; init; } = string.Empty;

    /// <summary>输出流（stdout/stderr）。</summary>
    public string Stream { get; init; } = "stdout";

    /// <summary>日志内容。</summary>
    public string Line { get; init; } = string.Empty;
}

/// <summary>执行成功（X1 / ExecSuccess）。</summary>
public sealed record ExecSuccess
{
    /// <summary>请求标识。</summary>
    public string RequestId { get; init; } = string.Empty;

    /// <summary>退出码。</summary>
    public int ExitCode { get; init; }
}

/// <summary>执行错误（X1 / ExecError）。</summary>
public sealed record ExecError
{
    /// <summary>请求标识。</summary>
    public string RequestId { get; init; } = string.Empty;

    /// <summary>错误消息（禁敏感信息）。</summary>
    public string Message { get; init; } = string.Empty;
}

/// <summary>心跳（X1）。</summary>
public sealed record Heartbeat
{
    /// <summary>发送时间（UTC 毫秒）。</summary>
    public long Timestamp { get; init; }
}

/// <summary>领域事件广播包（X1 / Event）。</summary>
public sealed record EventEnvelope
{
    /// <summary>事件 JSON（由 DomainEvent 序列化）。</summary>
    public string EventJson { get; init; } = string.Empty;
}

/// <summary>
/// 宿主控制指令（X1 / Control）。服务端（Desktop）发往 ModuleHost/Helper，
/// 用于优雅回收（drain）、热重载（reload）等。Worker 收到后按 Command 执行。
/// </summary>
public sealed record ControlCommand
{
    /// <summary>指令名（drain/reload）。</summary>
    public string Command { get; init; } = string.Empty;

    /// <summary>指令参数（可选）。</summary>
    public string Argument { get; init; } = string.Empty;
}
