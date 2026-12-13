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
        // Erlang：RabbitMQ 的运行时（erl.exe）。ERLANG_HOME 指向安装根——rabbitmq-server.bat
        // 靠它定位 erts，PATH 前置 bin 让脚本里的 erl 能被找到。缺这段时 RabbitMQ 只能
        // 「用户自己装 Erlang 并配环境变量」才能启动（档案里因此写着 Requires: erlang）。
        Contribution(ModuleFlags.Erlang, "bin", new Dictionary<string, string>
        {
            ["ERLANG_HOME"] = "{root}",
        }),
        Contribution(ModuleFlags.Memcached, "bin"),
        Contribution(ModuleFlags.Java, "bin"),
        Contribution(ModuleFlags.GoLang, "bin"),
        Contribution(ModuleFlags.DotNet, "bin"),
        Contribution(ModuleFlags.Composer, "bin"),
        Contribution(ModuleFlags.Elasticsearch, "bin"),
        Contribution(ModuleFlags.Minio, "bin", new Dictionary<string, string>
        {
            // MinIO 2023 之后拒绝"没有显式凭据"的启动：缺 MINIO_ROOT_USER/PASSWORD 直接退出。
            // 这是本机开发实例的默认凭据，仅注入 minio 子进程。
            ["MINIO_ROOT_USER"] = "flyenv",
            ["MINIO_ROOT_PASSWORD"] = "flyenv123",
        }),
        Contribution(ModuleFlags.Git, "bin"),
        Contribution(ModuleFlags.ZincSearch, "bin", new Dictionary<string, string>
        {
            // ZincSearch 首次启动要创建管理员；数据目录固定在安装根下，避免写进任意的当前目录。
            ["ZINC_FIRST_ADMIN_USER"] = "admin",
            ["ZINC_FIRST_ADMIN_PASSWORD"] = "Flyenv123!",
            ["ZINC_DATA_PATH"] = "{root}/data",
        }),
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
    private static EnvironmentContributionData Contribution(
        ModuleFlag flag, string binRel, Dictionary<string, string>? variables = null)
        => new()
        {
            Flag = flag,
            PathSegments = [new PathSegment { BinRelPath = binRel, Priority = 10 }],
            Variables = variables ?? new Dictionary<string, string>(),
        };
}
