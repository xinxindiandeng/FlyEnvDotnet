using FlyEnv.Core.Snapshot;

namespace FlyEnv.Application.Snapshot;

/// <summary>
/// 配置快照模型（开发文档 A4 / P8 不可变快照）。
/// 承载路径/模块开关等配置键值；实现 ISnapshotModel 以支持差异计算与广播。
/// </summary>
public sealed record ConfigSnapshot : ISnapshotModel
{
    /// <summary>配置键值表（路径/开关等）。</summary>
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();

    /// <inheritdoc />
    public IReadOnlyList<string> GetChangedPaths(ISnapshotModel other)
    {
        if (other is not ConfigSnapshot o)
            return Values.Keys.ToArray();

        var changed = new List<string>();
        foreach (var (key, value) in Values)
            if (!o.Values.TryGetValue(key, out var old) || old != value)
                changed.Add(key);
        foreach (var key in o.Values.Keys)
            if (!Values.ContainsKey(key))
                changed.Add(key);
        return changed;
    }
}
