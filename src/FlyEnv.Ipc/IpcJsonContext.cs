using System.Text.Json.Serialization;
using FlyEnv.Ipc.Protocol;

namespace FlyEnv.Ipc;

/// <summary>
/// IPC 协议 JSON 源生成上下文（X1 / 编程规范 §11 FLY-RED-2）。
/// 所有跨进程消息走源生成序列化（AOT 兼容），禁止反射/Newtonsoft。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(IpcEnvelope))]
[JsonSerializable(typeof(ProtocolHello))]
[JsonSerializable(typeof(CapabilityAdvertise))]
[JsonSerializable(typeof(InitSnapshot))]
[JsonSerializable(typeof(ExecRequest))]
[JsonSerializable(typeof(ExecLog))]
[JsonSerializable(typeof(ExecSuccess))]
[JsonSerializable(typeof(ExecError))]
[JsonSerializable(typeof(Heartbeat))]
[JsonSerializable(typeof(EventEnvelope))]
[JsonSerializable(typeof(ControlCommand))]
public partial class IpcJsonContext : JsonSerializerContext
{
}
