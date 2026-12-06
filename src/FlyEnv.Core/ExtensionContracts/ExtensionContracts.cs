using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Core.ExtensionContracts;

/// <summary>
/// 下载源种类（开发文档 C2 / 架构 §11.7）。
/// 内置 OneEnv 接口为主，自定义源支持 Api/UrlTemplate/ManifestFile/LocalDir。
/// </summary>
public enum PackageSourceKind
{
    /// <summary>内置 OneEnv 聚合接口（api.one-env.com/api/version/fetch）。</summary>
    OneEnvApi,

    /// <summary>厂商官方发布页/索引（如 nodejs.org/dist），绕过聚合接口直连。</summary>
    VendorApi,

    /// <summary>自定义 API 模板（POST 查询）。</summary>
    ApiTemplate,

    /// <summary>URL 模板（路径含 {version}/{os}/{arch} 占位）。</summary>
    UrlTemplate,

    /// <summary>本地清单文件（JSON 列出版本与地址）。</summary>
    ManifestFile,

    /// <summary>本地目录（扫描目录内已下载包）。</summary>
    LocalDir,
}

/// <summary>
/// 下载源清单条目（Manifest 的 sources 字段模型，开发文档 C2）。
/// 仅模型与接口；具体获取逻辑在 P1（A16/I11）实现，本阶段只定义契约。
/// </summary>
public sealed record SourceManifestEntry
{
    /// <summary>源唯一标识。</summary>
    public string SourceId { get; init; } = string.Empty;

    /// <summary>源种类。</summary>
    public PackageSourceKind Kind { get; init; }

    /// <summary>端点：URL 模板 / 清单路径 / 目录路径（按 Kind 解释）。</summary>
    public string Endpoint { get; init; } = string.Empty;

    /// <summary>适用模块范围（app 规范名；空表示全部）。</summary>
    public IReadOnlyList<string> Scopes { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 下载源契约（开发文档 C2 / P12 贡献接口，开放扩展点）。
/// 新下载源走此接口实现，禁止修改核心加 if 分支（P2）。
/// </summary>
public interface IPackageSource
{
    /// <summary>源唯一标识。</summary>
    string SourceId { get; }

    /// <summary>源种类。</summary>
    PackageSourceKind Kind { get; }

    /// <summary>
    /// 查询指定模块的在线版本。
    /// </summary>
    /// <param name="query">包查询（含平台维度）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>在线版本项（不可变列表）。</returns>
    ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct);
}

/// <summary>来源可信度判定（P0 无 OS 沙箱，受信边界由来源信任补偿）。
/// 内置 OneEnv（builtin. 前缀）受信；自定义源按不受信处理，安装前需 UI 确认提醒。</summary>
public static class SourceTrust
{
    /// <summary>来源是否受信（内置签名源）。</summary>
    public static bool IsTrusted(string? sourceId)
        => !string.IsNullOrEmpty(sourceId)
           && sourceId.StartsWith(PackageConventions.SourceIdPrefixBuiltin, StringComparison.OrdinalIgnoreCase);

    /// <summary>不受信来源的版本是否需要安装前确认；内置受信源直接放行。</summary>
    /// <param name="sourceId">来源标识（可 null/空）。空视为不受信，保守需确认。</param>
    public static bool RequiresUntrustedConfirm(string? sourceId) => !IsTrusted(sourceId);
}
