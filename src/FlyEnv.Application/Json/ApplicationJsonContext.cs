using System.Text.Json.Serialization;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages.Sweep;
using FlyEnv.Application.Snapshot;

namespace FlyEnv.Application.Json;

/// <summary>
/// Application 层 JSON 源生成上下文（编程规范 §11 FLY-RED-2）。
/// 覆盖审计事件与配置快照等本层序列化类型（组合根构造 AtomicFileStore 用）。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AuditEvent))]
[JsonSerializable(typeof(ConfigSnapshot))]
[JsonSerializable(typeof(Dictionary<string, string>))]
// 商店遍历报告（JSONL）：每行一个 SweepResult，供 CI 汇总与人工排查。
[JsonSerializable(typeof(SweepResult))]
public partial class ApplicationJsonContext : JsonSerializerContext
{
}
