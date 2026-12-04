using System.Collections.Generic;

namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 包内文件清单项（差分更新，P7 验收 5）。
/// 描述某版本包内单个文件的相对路径与内容 SHA256（用于新旧版本对比）。
/// </summary>
public sealed record PackageManifestFile
{
    /// <summary>相对安装根的文件路径（zip 内/安装布局路径，正斜杠分隔）。</summary>
    public string RelativePath { get; init; } = string.Empty;

    /// <summary>文件内容 SHA256（旧/新版本对比基准，判定是否变更）。</summary>
    public string Sha256 { get; init; } = string.Empty;
}

/// <summary>
/// 包版本文件清单（差分更新对比基准）。
/// 源仓库按版本暴露清单，供 IDiffProvider 切入差分。
/// </summary>
public sealed record PackageManifest
{
    /// <summary>所属版本号。</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>文件清单。</summary>
    public IReadOnlyList<PackageManifestFile> Files { get; init; } = new List<PackageManifestFile>();

    /// <summary>清单签名（ECDSA P-256/SHA256 对规范化载荷，Base64；未配置公钥时可为空）。</summary>
    public string? Signature { get; init; }
}

/// <summary>
/// 差分计算结果（IDiffProvider 出参）。
/// </summary>
public sealed record DiffResult
{
    /// <summary>是否可差分（新旧清单齐备）；false 时调用方回退全量安装。</summary>
    public bool IsApplicable { get; init; }

    /// <summary>是否存在需下载的新增/变更文件。</summary>
    public bool HasChanges { get; init; }

    /// <summary>需下载的文件相对路径（新增 + 内容变更，稳定排序）。</summary>
    public IReadOnlyList<string> ChangedPaths { get; init; } = new List<string>();
}

/// <summary>
/// 差分提供者契约（P7 验收 5）。
/// 对比已安装版本与目标版本的 manifest，产出差异文件清单并判定是否可差分。
/// </summary>
public interface IDiffProvider
{
    /// <summary>计算两版本 manifest 的差异文件清单。</summary>
    /// <param name="installed">已安装版本清单（可为 null，表示无从差分）。</param>
    /// <param name="target">目标版本清单。</param>
    /// <returns>差分结果。</returns>
    DiffResult ComputeDiff(PackageManifest? installed, PackageManifest? target);
}