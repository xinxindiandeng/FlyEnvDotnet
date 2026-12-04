using System.IO;
using System.Linq;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Platform;
using Serilog;

namespace FlyEnv.Application.Packages;

/// <summary>
/// 包目录对账器（A11 / P2 验收清单 5）。
/// 启动时扫描 paths.modules → 修正 PackageIndex：
/// 1. 磁盘有、索引无 → 补登为 Installed（手动拷入的包目录）
/// 2. 磁盘无、索引有 Installed → 移除索引条目（手动删除的包目录）
/// 3. 磁盘有、索引有 → 保持不变（幂等）
/// </summary>
public sealed class PackageReconciler
{
    private readonly IPackageStore _store;
    private readonly IPathConfiguration _paths;
    private readonly IPlatformInfo _platform;

    /// <summary>构造对账器。</summary>
    /// <param name="store">包索引存储（I10）。</param>
    /// <param name="paths">路径配置（I3）。</param>
    /// <param name="platform">当前平台信息（构造对账条目的标识）。</param>
    public PackageReconciler(IPackageStore store, IPathConfiguration paths, IPlatformInfo platform)
    {
        _store = store;
        _paths = paths;
        _platform = platform;
    }

    /// <summary>
    /// 执行对账：扫描 modules 目录，修正 PackageIndex。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>对账结果（新增数、移除数）。</returns>
    public async Task<ReconcileResult> ReconcileAsync(CancellationToken ct)
    {
        var modulesDir = _paths.ModulesDir;
        var diskApps = ScanDiskApps(modulesDir);
        var indexEntries = await _store.ListAsync(null, ct).ConfigureAwait(false);

        var added = 0;
        var removed = 0;

        // 1. 磁盘有、索引无 → 补登
        foreach (var (app, version) in diskApps)
        {
            var id = new PackageIdentity
            {
                App = new Core.ModuleContracts.ModuleFlag(app),
                Os = _platform.Id,
                Arch = _platform.Arch,
                Libc = _platform.Libc,
                Version = version,
            };

            var existing = await _store.ResolveAsync(id, ct).ConfigureAwait(false);
            if (existing is null)
            {
                var extractDir = Path.Combine(modulesDir, app, version);
                await _store.RegisterAsync(new PackageIndexEntry
                {
                    Identity = id,
                    State = PackageState.Installed,
                    ExtractDir = extractDir,
                    Url = string.Empty,
                    ZipPath = string.Empty,
                }, ct).ConfigureAwait(false);
                added++;
                Log.Information("对账补登：{Key}", id.IdentityKey);
            }
        }

        // 2. 磁盘无、索引有 Installed → 移除
        foreach (var entry in indexEntries.Where(e => e.State == PackageState.Installed))
        {
            var app = entry.Identity.App.Name;
            var version = entry.Identity.Version;
            var expectedDir = Path.Combine(modulesDir, app, version);
            if (!Directory.Exists(expectedDir))
            {
                await _store.RemoveAsync(entry.Identity, ct).ConfigureAwait(false);
                removed++;
                Log.Information("对账移除（目录已删）：{Key}", entry.Identity.IdentityKey);
            }
        }

        if (added > 0 || removed > 0)
            Log.Information("对账完成：补登 {Added}，移除 {Removed}", added, removed);

        return new ReconcileResult { Added = added, Removed = removed };
    }

    /// <summary>
    /// 扫描 modules 目录，返回 (app, version) 对。
    /// 约定：modules/&lt;app&gt;/&lt;version&gt;/ 两层结构。
    /// </summary>
    /// <param name="modulesDir">模块根目录。</param>
    /// <returns>全部磁盘上存在的 (app, version) 对。</returns>
    private static HashSet<(string App, string Version)> ScanDiskApps(string modulesDir)
    {
        var result = new HashSet<(string, string)>();
        if (!Directory.Exists(modulesDir))
            return result;

        foreach (var appDir in Directory.EnumerateDirectories(modulesDir))
        {
            var app = Path.GetFileName(appDir);
            foreach (var verDir in Directory.EnumerateDirectories(appDir))
            {
                var version = Path.GetFileName(verDir);
                // 跳过隐藏目录（如 .DS_Store 残留）
                if (!version.StartsWith("."))
                    result.Add((app, version));
            }
        }

        return result;
    }
}

/// <summary>
/// 对账结果。
/// </summary>
public sealed record ReconcileResult
{
    /// <summary>补登条目数（磁盘有、索引无）。</summary>
    public int Added { get; init; }

    /// <summary>移除条目数（磁盘无、索引有 Installed）。</summary>
    public int Removed { get; init; }
}
