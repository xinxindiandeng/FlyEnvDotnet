using System.Collections.Generic;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Sources;

namespace FlyEnv.Application.Packages;

/// <summary>
/// 源注册表（A16/P1）。
/// 按模块标识解析适用源：内置源（builtin. 前缀）优先，自定义源按 scopes 过滤（空=全量）。
/// </summary>
public sealed class SourceRegistry : ISourceRegistry
{
    private readonly List<SourceEntry> _entries = new();
    private readonly object _gate = new();

    /// <summary>由内置源与自定义源配置构造。</summary>
    /// <param name="builtin">内置源（如 OneEnvSource）。</param>
    /// <param name="custom">自定义源配置列表（声明式）。</param>
    public SourceRegistry(IPackageSource builtin, IEnumerable<CustomSourceConfig> custom)
    {
        Register(builtin);
        foreach (var cfg in custom)
            Register(new CustomSource(cfg), cfg.Scopes);
    }

    /// <inheritdoc />
    public void Register(IPackageSource source)
    {
        lock (_gate) _entries.Add(new SourceEntry(source, Array.Empty<string>()));
    }

    /// <summary>注册带作用域的自定义源。</summary>
    /// <param name="source">自定义源。</param>
    /// <param name="scopes">适用模块范围（app 规范名）。</param>
    public void Register(IPackageSource source, IReadOnlyList<string> scopes)
    {
        lock (_gate) _entries.Add(new SourceEntry(source, scopes));
    }

    /// <summary>列出全部已注册源（内置优先，含自定义源），供 CLI/诊断只读查看。</summary>
    /// <returns>源快照。</returns>
    public IReadOnlyList<IPackageSource> ListAll()
    {
        lock (_gate) return _entries.Select(e => e.Source).ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<IPackageSource> Resolve(ModuleFlag flag)
    {
        List<SourceEntry> snapshot;
        lock (_gate) snapshot = new List<SourceEntry>(_entries);

        // 内置源优先，自定义源按 scopes 匹配（空 scopes=全量）。
        var builtin = snapshot.Where(e => e.Source.SourceId.StartsWith(PackageConventions.SourceIdPrefixBuiltin, System.StringComparison.OrdinalIgnoreCase));
        var custom = snapshot
            .Where(e => !e.Source.SourceId.StartsWith(PackageConventions.SourceIdPrefixBuiltin, System.StringComparison.OrdinalIgnoreCase))
            .Where(e => ScopesMatch(e.Scopes, flag));
        return builtin.Concat(custom).Select(e => e.Source).ToArray();
    }

    private static bool ScopesMatch(IReadOnlyList<string> scopes, ModuleFlag flag)
        => scopes.Count == 0 || scopes.Contains(flag.Name);

    // 源与作用域的不可变配对（避免元组元素名在泛型中丢失）。
    private sealed record SourceEntry(IPackageSource Source, IReadOnlyList<string> Scopes);
}
