using System.Text.Json.Serialization;
using FlyEnv.Infrastructure.Elevation;

namespace FlyEnv.Infrastructure.Json;

/// <summary>
/// Infrastructure 层 JSON 源生成上下文（X7 / 编程规范 §11）。
/// 覆盖下载源 DTO（OneEnv 请求/响应、自定义源清单）与提权请求/结果（Elevation）；
/// Core 值对象复用 FlyEnvJsonContext。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(OneEnvQueryBody))]
[JsonSerializable(typeof(OneEnvData))]
[JsonSerializable(typeof(OneEnvResponse))]
[JsonSerializable(typeof(LocalManifest))]
[JsonSerializable(typeof(NodeDistRelease[]))]
[JsonSerializable(typeof(SourceFileModel))]
[JsonSerializable(typeof(ElevationRequest))]
[JsonSerializable(typeof(ElevationResult))]
internal partial class InfrastructureJsonContext : JsonSerializerContext
{
}

/// <summary>OneEnv 请求体（{app,os,arch}，复刻原版接口）。</summary>
public sealed record OneEnvQueryBody(string App, string Os, string Arch);

/// <summary>OneEnv 版本数据项（url/version/mVersion）。</summary>
public sealed record OneEnvData(string Url, string Version, string MVersion);

/// <summary>OneEnv 响应（{data:[...]}）。</summary>
public sealed record OneEnvResponse(IReadOnlyList<OneEnvData>? Data);

/// <summary>自定义源本地清单（{packages:[...]}）。</summary>
public sealed record LocalManifest(IReadOnlyList<OneEnvData>? Packages);

/// <summary>Node 官方发布索引条目（https://nodejs.org/dist/index.json，只取版本号）。</summary>
public sealed record NodeDistRelease(string Version);

/// <summary>
/// 运行目录 sources.json 的根模型：用户声明的备用源清单（见 <see cref="Sources.SourceFileLoader"/>）。
/// 用字符串 Kind 而不是枚举，配置文件可读（"UrlTemplate"/"ManifestFile"/"LocalDir"）。
/// </summary>
public sealed record SourceFileModel(IReadOnlyList<SourceFileEntry>? Sources);

/// <summary>sources.json 的单个源条目（与 CustomSourceConfig 字段对齐，Kind 为字符串）。</summary>
public sealed record SourceFileEntry(
    string? SourceId,
    string? Kind,
    string? Template,
    string? ManifestPath,
    string? LocalDir,
    IReadOnlyList<string>? Scopes,
    IReadOnlyList<string>? Versions);
