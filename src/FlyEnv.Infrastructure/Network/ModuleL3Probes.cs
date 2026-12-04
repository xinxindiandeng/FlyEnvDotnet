using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;

namespace FlyEnv.Infrastructure.Network;

/// <summary>
/// 官方模块 L3 协议探活目录（开发文档 M1.3 探活列 / P4 步骤 4）。
/// 数据面静态表：flag → 探活协议 + 默认端口；组合根遍历注册到 A7（RegisterL3）。
/// 语言运行时/工具型（php/node/python/java/golang/dotnet/ruby/git/composer）无常驻服务，不登记（M1.3）。
/// 端口选取：声明端口含默认口 → 默认口；否则首口（档案 ports 首位=主服务口约定）；空 → 默认口。
/// 未收录模块自动降级 L1+L2（A7 验收 9），自定义模块可经同一入口注册。
/// </summary>
public static class ModuleL3Probes
{
    /// <summary>全部官方模块协议探活登记（按 M1.3 探活列）。</summary>
    public static IReadOnlyList<ModuleProtocolProbe> All { get; } =
    [
        // Web 服务器：HTTP 任意状态行即存活（M1.3「HTTP 探活」）。
        Entry(ModuleFlags.Nginx, 80, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 80), "/", ct)),
        Entry(ModuleFlags.Apache, 80, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 80), "/", ct)),
        // ponytail: Caddy 用 / 而非 M1.3 的 /health——默认 Caddyfile 无 /health 路由（404 亦存活）；
        // 升级路径：站点生成 Caddyfile 时附带 /health 应答路由。
        Entry(ModuleFlags.Caddy, 80, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 80), "/", ct)),
        Entry(ModuleFlags.FrankenPHP, 80, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 80), "/", ct)),
        Entry(ModuleFlags.Tomcat, 8080, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 8080), "/", ct)),
        // 数据库：免凭据协议往返。
        Entry(ModuleFlags.Mysql, 3306, (p, ct) => ProtocolProbes.MySqlAsync(SelectPort(p, 3306), ct)),
        Entry(ModuleFlags.MariaDB, 3306, (p, ct) => ProtocolProbes.MySqlAsync(SelectPort(p, 3306), ct)),
        Entry(ModuleFlags.PostgreSQL, 5432, (p, ct) => ProtocolProbes.PostgreSqlAsync(SelectPort(p, 5432), ct)),
        Entry(ModuleFlags.Mongodb, 27017, (p, ct) => ProtocolProbes.MongoDbAsync(SelectPort(p, 27017), ct)),
        Entry(ModuleFlags.ClickHouse, 8123, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 8123), "/ping", ct)),
        // 缓存/队列。
        Entry(ModuleFlags.Redis, 6379, (p, ct) => ProtocolProbes.RedisAsync(SelectPort(p, 6379), ct)),
        Entry(ModuleFlags.Memcached, 11211, (p, ct) => ProtocolProbes.MemcachedAsync(SelectPort(p, 11211), ct)),
        Entry(ModuleFlags.RabbitMQ, 5672, (p, ct) => ProtocolProbes.AmqpAsync(SelectPort(p, 5672), ct)),
        // 搜索/对象存储：各自内置健康端点（M1.3）。
        Entry(ModuleFlags.Elasticsearch, 9200, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 9200), "/_cluster/health", ct)),
        Entry(ModuleFlags.MeiliSearch, 7700, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 7700), "/health", ct)),
        Entry(ModuleFlags.Solr, 8983, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 8983), "/", ct)),
        Entry(ModuleFlags.Minio, 9000, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 9000), "/minio/health/live", ct)),
        // 服务治理/其他守护进程：HTTP 管理面。
        Entry(ModuleFlags.Consul, 8500, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 8500), "/v1/status/leader", ct)),
        Entry(ModuleFlags.Ollama, 11434, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 11434), "/", ct)),
        Entry(ModuleFlags.Mailpit, 8025, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 8025), "/", ct)),
        Entry(ModuleFlags.AdGuardHome, 3000, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 3000), "/", ct)),
        Entry(ModuleFlags.Emqx, 18083, (p, ct) => ProtocolProbes.HttpAsync(SelectPort(p, 18083), "/status", ct)),
    ];

    /// <summary>
    /// 端口选取（约定：档案 ports 声明顺序首位=主服务口）：
    /// 声明含默认口 → 默认口（用户改端口但保留默认口旁听时仍探主口）；
    /// 不含 → 首口（全自定义端口场景）；未声明 → 默认口（AggregateHealthAsync 现场探测路径）。
    /// </summary>
    /// <param name="ports">运行态声明端口（可空表）。</param>
    /// <param name="defaultPort">模块默认探活端口。</param>
    /// <returns>本次探活使用的端口。</returns>
    public static int SelectPort(IReadOnlyList<int> ports, int defaultPort)
        => ports.Contains(defaultPort) ? defaultPort : ports.Count > 0 ? ports[0] : defaultPort;

    /// <summary>构造登记项。</summary>
    private static ModuleProtocolProbe Entry(ModuleFlag flag, int defaultPort, ServiceProtocolProbe probe)
        => new(flag, defaultPort, probe);
}

/// <summary>单模块协议探活登记（M1.3 目录条目）。</summary>
/// <param name="Flag">模块标识。</param>
/// <param name="DefaultPort">默认探活端口（端口选取回退基线）。</param>
/// <param name="Probe">探活委托（入参声明端口，内部自行选取）。</param>
public sealed record ModuleProtocolProbe(ModuleFlag Flag, int DefaultPort, ServiceProtocolProbe Probe);
