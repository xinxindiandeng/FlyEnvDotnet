using System.Text.Json.Serialization;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.PlatformProfiles;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Core.Json;

/// <summary>
/// System.Text.Json 源生成上下文（开发文档 X7 / 编程规范 §11 FLY-RED-2）。
/// 本工程禁止运行时反射序列化（Newtonsoft 禁用），所有 JSON 走源生成（AOT 兼容）。
/// 覆盖跨进程/存储复用的核心值对象；Ipc/Infrastructure 各自扩展上下文。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PackageIdentity))]
[JsonSerializable(typeof(OnlineVersionItem))]
[JsonSerializable(typeof(SoftInstalled))]
[JsonSerializable(typeof(FileRef))]
[JsonSerializable(typeof(Site))]
[JsonSerializable(typeof(VersionId))]
[JsonSerializable(typeof(ModuleFlag))]
[JsonSerializable(typeof(DatabaseConnectionInfo))]
[JsonSerializable(typeof(PackageQuery))]
[JsonSerializable(typeof(PackageSpec))]
[JsonSerializable(typeof(ModuleFlag))]
[JsonSerializable(typeof(ModuleDescriptor))]
[JsonSerializable(typeof(PackageState))]
[JsonSerializable(typeof(DownloadRequest))]
[JsonSerializable(typeof(DownloadProgress))]
[JsonSerializable(typeof(DownloadResult))]
[JsonSerializable(typeof(PackageIndexEntry))]
[JsonSerializable(typeof(CustomSourceConfig))]
[JsonSerializable(typeof(PackageSourceKind))]
[JsonSerializable(typeof(SourceManifestEntry))]
[JsonSerializable(typeof(PackageIndex))]
[JsonSerializable(typeof(PlatformProfile))]
[JsonSerializable(typeof(ModuleProfile))]
[JsonSerializable(typeof(VersionProbeConfig))]
[JsonSerializable(typeof(PlatformSection))]
[JsonSerializable(typeof(PackageRef))]
[JsonSerializable(typeof(ExtensionIndexEntry))]
[JsonSerializable(typeof(ExtensionIndex))]
[JsonSerializable(typeof(ExtensionRepositoryConfig))]
[JsonSerializable(typeof(UserNotification))]
[JsonSerializable(typeof(NotificationLevel))]
public partial class FlyEnvJsonContext : JsonSerializerContext
{
}
