using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 包索引条目（PackageIndex 登记单元，I10 / 验收清单 6）。
/// 由 identity 唯一键定位：zipPath→解压目录→状态→校验和→来源。
/// </summary>
public sealed record PackageIndexEntry
{
    /// <summary>包标识主键。</summary>
    public PackageIdentity Identity { get; init; } = new();

    /// <summary>压缩包落盘路径（paths.downloads 下）。</summary>
    public string ZipPath { get; init; } = string.Empty;

    /// <summary>解压目录（paths.modules/&lt;app&gt;/&lt;version&gt;/）。</summary>
    public string ExtractDir { get; init; } = string.Empty;

    /// <summary>当前包状态（A16 状态机）。</summary>
    public PackageState State { get; init; }

    /// <summary>SHA256 校验和（下载后记录）。</summary>
    public string? Sha256 { get; init; }

    /// <summary>来源下载地址。</summary>
    public string Url { get; init; } = string.Empty;
}
