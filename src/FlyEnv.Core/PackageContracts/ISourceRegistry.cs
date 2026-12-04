using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 源注册表契约（A16/P1）。
/// 按模块标识解析适用的下载源集合（内置 OneEnv + 作用域匹配的自定义源）。
/// </summary>
public interface ISourceRegistry
{
    /// <summary>注册一个下载源（内置或自定义）。</summary>
    /// <param name="source">下载源实现。</param>
    void Register(IPackageSource source);

    /// <summary>
    /// 解析某模块适用的下载源（按 scopes 过滤自定义源，内置源始终包含）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <returns>有序源列表（内置优先，自定义按注册顺序）。</returns>
    IReadOnlyList<IPackageSource> Resolve(ModuleFlag flag);
}
