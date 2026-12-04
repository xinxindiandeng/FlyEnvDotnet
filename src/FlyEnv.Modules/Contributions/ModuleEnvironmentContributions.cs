using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Modules.Contributions;

/// <summary>
/// 模块环境注入声明静态表（P2 I5 数据面）。
/// 1a 官方模块的 PATH 注入段与私有变量登记（只登记，P3 才渲染生效）。
/// 数据面无 DI 依赖；由组合根收集注入 EnvironmentContributionRegistry。
/// </summary>
public static class ModuleEnvironmentContributions
{
    /// <summary>全部环境注入声明（与 ModuleFlags 词汇一致）。</summary>
    public static IReadOnlyList<EnvironmentContributionData> All { get; } =
    [
        Contribution(ModuleFlags.Nginx, "bin"),
        Contribution(ModuleFlags.Apache, "bin"),
        Contribution(ModuleFlags.Caddy, "bin"),
        Contribution(ModuleFlags.Mysql, "bin"),
        Contribution(ModuleFlags.MariaDB, "bin"),
        Contribution(ModuleFlags.PostgreSQL, "bin"),
        Contribution(ModuleFlags.Redis, "bin"),
        Contribution(ModuleFlags.Php, "bin"),
        Contribution(ModuleFlags.Node, "bin"),
        Contribution(ModuleFlags.Python, "bin"),
        // 1b 常用批（P2 M2）。
        Contribution(ModuleFlags.Mongodb, "bin"),
        Contribution(ModuleFlags.ClickHouse, "bin"),
        Contribution(ModuleFlags.RabbitMQ, "sbin"),
        Contribution(ModuleFlags.Memcached, "bin"),
        Contribution(ModuleFlags.Java, "bin"),
        Contribution(ModuleFlags.GoLang, "bin"),
        Contribution(ModuleFlags.DotNet, "bin"),
        Contribution(ModuleFlags.Composer, "bin"),
        Contribution(ModuleFlags.Elasticsearch, "bin"),
        Contribution(ModuleFlags.Minio, "bin"),
        Contribution(ModuleFlags.Git, "bin"),
        // 1c 扩展批（P2 M3）。
        Contribution(ModuleFlags.Tomcat, "bin"),
        Contribution(ModuleFlags.FrankenPHP, "bin"),
        Contribution(ModuleFlags.MeiliSearch, "bin"),
        Contribution(ModuleFlags.Consul, "bin"),
        Contribution(ModuleFlags.Solr, "bin"),
        Contribution(ModuleFlags.Ruby, "bin"),
        Contribution(ModuleFlags.Ollama, "bin"),
        Contribution(ModuleFlags.Mailpit, "bin"),
        Contribution(ModuleFlags.AdGuardHome, "bin"),
        Contribution(ModuleFlags.Emqx, "bin"),
    ];

    // 构造单模块声明：注入安装根/bin（PATH 段，优先级 10）。
    private static EnvironmentContributionData Contribution(ModuleFlag flag, string binRel)
        => new()
        {
            Flag = flag,
            PathSegments = [new PathSegment { BinRelPath = binRel, Priority = 10 }],
            Variables = new Dictionary<string, string>(),
        };
}
