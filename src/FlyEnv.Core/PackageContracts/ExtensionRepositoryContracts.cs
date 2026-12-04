using System.Collections.Generic;

namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 扩展仓库索引条目（X2）。
/// 每条记录描述一个可安装版本的下载地址与可选校验和。
/// </summary>
public sealed record ExtensionIndexEntry
{
    /// <summary>版本号。</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>下载地址。</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>SHA256 校验和（可选，空表示不校验）。</summary>
    public string? Sha256 { get; init; }

    /// <summary>次要版本段（用于排序，可选）。</summary>
    public string? MVersion { get; init; }
}

/// <summary>
/// 扩展仓库索引文档（X2）。
/// 索引 JSON 反序列化模型；由 ExtensionRepositorySource 从远程拉取。
/// </summary>
public sealed record ExtensionIndex
{
    /// <summary>索引格式版本（当前 "1"）。</summary>
    public string Format { get; init; } = "1";

    /// <summary>源显示名。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>版本条目列表。</summary>
    public IReadOnlyList<ExtensionIndexEntry> Versions { get; init; } = new List<ExtensionIndexEntry>();

    /// <summary>
    /// 索引签名（X2/I4 fail-closed，P4 结转）。
    /// Base64(ECDSA P-256/SHA256) over 规范化载荷（去除本字段后的索引源生成序列化字节）；
    /// 配置公钥时缺失或不匹配即拒绝该索引（fail-closed）。
    /// </summary>
    public string? Signature { get; init; }
}

/// <summary>
/// 扩展仓库配置（X2 / 声明式）。
/// 由用户在 Manifest 中声明，供 PackageComposition 注入到 SourceRegistry。
/// </summary>
public sealed record ExtensionRepositoryConfig
{
    /// <summary>源唯一标识（"ext.&lt;name&gt;"）。</summary>
    public string SourceId { get; init; } = string.Empty;

    /// <summary>索引 JSON 地址列表（镜像 failover：按顺序尝试直到成功）。</summary>
    public IReadOnlyList<string> IndexUrls { get; init; } = new List<string>();

    /// <summary>适用模块范围（app 规范名；空表示全部）。</summary>
    public IReadOnlyList<string> Scopes { get; init; } = new List<string>();

    /// <summary>签名公钥（可选；提供时索引 JSON 须含签名字段且校验通过）。</summary>
    public string? PublicKey { get; init; }
}
