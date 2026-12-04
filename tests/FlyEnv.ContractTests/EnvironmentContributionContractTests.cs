using FlyEnv.Core.ModuleContracts;
using FlyEnv.Modules.Contributions;

namespace FlyEnv.ContractTests;

/// <summary>
/// I5 环境注入声明契约测试（P2 / 数据面）。
/// 断言：每个 1a 官方模块在贡献表中存在一致条目（flag 匹配、含 PATH 注入段）。
/// 渲染生效留 P3（A17），本阶段只验登记完整性。
/// </summary>
[Trait("Category", "Contract")]
public class EnvironmentContributionContractTests
{
    // 1a 批 10 模块（与 P2 覆盖清单一致）。
    private static readonly ModuleFlag[] OneABatch =
    [
        ModuleFlags.Nginx, ModuleFlags.Apache, ModuleFlags.Caddy, ModuleFlags.Mysql, ModuleFlags.MariaDB,
        ModuleFlags.PostgreSQL, ModuleFlags.Redis, ModuleFlags.Php, ModuleFlags.Node, ModuleFlags.Python,
    ];

    [Fact(DisplayName = "1a 每模块均有环境注入声明（flag 一致 + PATH 段非空）")]
    public void Every1aModule_HasContribution()
    {
        var contributions = ModuleEnvironmentContributions.All;

        foreach (var flag in OneABatch)
        {
            var entry = contributions.FirstOrDefault(c => c.Flag == flag);
            entry.Should().NotBeNull($"模块 {flag} 应有环境注入声明");
            entry!.PathSegments.Should().NotBeEmpty($"模块 {flag} 应声明 PATH 注入段");
        }
    }
}
