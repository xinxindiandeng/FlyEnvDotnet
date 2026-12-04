using System;
using System.Collections.Generic;
using System.Linq;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Infrastructure.Download;

/// <summary>
/// manifest 差分提供者（P7 验收 5）。
/// 以「相对路径 + SHA256」对比新旧清单：
/// 新增路径或内容变更 → 记为需下载；路径相同且 SHA256 相同 → 复用旧文件。
/// 任一清单缺失 → 不可差分（IsApplicable=false，调用方回退全量）。
/// </summary>
public sealed class ManifestDiffProvider : IDiffProvider
{
    /// <inheritdoc />
    public DiffResult ComputeDiff(PackageManifest? installed, PackageManifest? target)
    {
        // 新旧清单任一缺失 → 无从对比，回退全量。
        if (installed is null || target is null)
            return new DiffResult
            {
                IsApplicable = false,
                HasChanges = true,
                ChangedPaths = target?.Files.Select(f => f.RelativePath).OrderBy(p => p, StringComparer.Ordinal).ToList() ?? new List<string>(),
            };

        // 以相对路径索引已安装清单的 SHA256，比对目标清单。
        var map = installed.Files.ToDictionary(f => f.RelativePath, f => f.Sha256, StringComparer.OrdinalIgnoreCase);
        var changed = target.Files
            .Where(f => !map.TryGetValue(f.RelativePath, out var sha)
                        || !string.Equals(sha, f.Sha256, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.RelativePath)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        return new DiffResult { IsApplicable = true, HasChanges = changed.Count > 0, ChangedPaths = changed };
    }
}