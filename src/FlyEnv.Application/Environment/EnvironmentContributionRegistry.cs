using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Environment;

/// <summary>
/// 环境注入声明注册表（I5 数据面）。
/// 收集各模块环境注入声明（PATH 段/私有变量），只登记不渲染（渲染生效留 P3/A17）。
/// 经 ModuleCatalog 注入并由组合根装配；MCP/UI 可查询。
/// </summary>
public sealed class EnvironmentContributionRegistry
{
    private readonly Dictionary<ModuleFlag, EnvironmentContributionData> _byFlag = new();

    /// <summary>全部已登记声明。</summary>
    public IReadOnlyList<EnvironmentContributionData> All => _byFlag.Values.ToArray();

    /// <summary>
    /// 登记一批声明（同 flag 覆盖，幂等）。
    /// </summary>
    /// <param name="contributions">声明列表。</param>
    public void Register(IEnumerable<EnvironmentContributionData> contributions)
    {
        foreach (var contribution in contributions)
            _byFlag[contribution.Flag] = contribution;
    }

    /// <summary>按模块标识解析声明。</summary>
    /// <param name="flag">模块标识。</param>
    /// <returns>声明或 null。</returns>
    public EnvironmentContributionData? Resolve(ModuleFlag flag)
        => _byFlag.TryGetValue(flag, out var contribution) ? contribution : null;
}
