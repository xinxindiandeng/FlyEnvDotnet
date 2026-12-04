using System.Collections.Generic;

namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 包索引容器（I10 PackageIndex 持久化单元）。
/// 包裹条目列表；经 AtomicFileStore 原子读写（AOT 安全，禁 SQLite 反射，P12 复用）。
/// </summary>
public sealed record PackageIndex
{
    /// <summary>全部已登记包条目（按 identity 唯一）。</summary>
    public IReadOnlyList<PackageIndexEntry> Entries { get; init; } = new List<PackageIndexEntry>();
}
