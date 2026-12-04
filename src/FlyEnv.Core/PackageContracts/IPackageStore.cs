using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 包索引存储契约（I10 / 验收清单 6）。
/// 登记/查询/列表/移除；实现复用 AtomicFileStore（AOT 安全，禁 SQLite 反射）。
/// </summary>
public interface IPackageStore
{
    /// <summary>登记或更新一个包索引条目。</summary>
    /// <param name="entry">条目。</param>
    /// <param name="ct">取消令牌。</param>
    Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct);

    /// <summary>按标识解析条目（不存在返回 null）。</summary>
    /// <param name="id">包标识。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>条目或 null。</returns>
    Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct);

    /// <summary>列出包（flag=null 表示全部）。</summary>
    /// <param name="flag">模块过滤（null=全部）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>条目列表。</returns>
    Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct);

    /// <summary>移除某标识的条目。</summary>
    /// <param name="id">包标识。</param>
    /// <param name="ct">取消令牌。</param>
    Task RemoveAsync(PackageIdentity id, CancellationToken ct);
}
