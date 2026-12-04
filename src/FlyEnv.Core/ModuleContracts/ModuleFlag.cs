using System.Text.Json.Serialization;

namespace FlyEnv.Core.ModuleContracts;

/// <summary>
/// 模块分类（架构 §9.5 / 开发文档 C1）。
/// 与原始 FlyEnv 的 16+ 分类对齐；新增分类须在此枚举扩展并保持单一事实源（P7）。
/// </summary>
public enum ModuleCategory
{
    /// <summary>命令行工具型（git/composer 等），无独立服务进程。</summary>
    Console,

    /// <summary>站点型（phpMyAdmin 等 Web 管理端）。</summary>
    Site,

    /// <summary>AI 编码辅助（aider 等）。</summary>
    AiCoding,

    /// <summary>AI 运行时（ollama 等）。</summary>
    Ai,

    /// <summary>容器运行时（docker/podman）。</summary>
    ContainerRuntime,

    /// <summary>网络隧道（frpc/frps）。</summary>
    NetworkTunnel,

    /// <summary>Web 服务器（nginx/caddy/apache）。</summary>
    WebServer,

    /// <summary>编程语言运行时（php/node/python/java/golang/dotnet 等）。</summary>
    Language,

    /// <summary>数据库服务器（mysql/postgresql/mongodb 等）。</summary>
    DataBaseServer,

    /// <summary>缓存与消息队列（redis/memcached/rabbitmq 等）。</summary>
    CacheAndQueue,

    /// <summary>服务治理（nacos/consul 等）。</summary>
    ServiceGovernance,

    /// <summary>邮件服务器（mailpit 等）。</summary>
    EmailServer,

    /// <summary>DNS 服务器（adguardhome 等）。</summary>
    DnsServer,

    /// <summary>FTP 服务器（pureftpd 等）。</summary>
    FtpServer,

    /// <summary>搜索引擎（elasticsearch/solr 等）。</summary>
    SearchEngine,

    /// <summary>对象存储（minio 等）。</summary>
    ObjectStorage,

    /// <summary>未归入上述分类的其他模块。</summary>
    Other,
}

/// <summary>
/// 模块标识：强类型、不可变、值语义（开发文档 C1）。
/// 作为所有模块/服务/安装型契约的统一主键，并用于注册表、快照、MCP 元数据、UI 目录。
/// 不变量（P8）：一旦构造即不可变；全局唯一（由 ModuleFlags 常量保证命名唯一）。
/// </summary>
public readonly record struct ModuleFlag
{
    /// <summary>规范名（kebab-case 小写，如 "nginx"），全局唯一且不可变。</summary>
    public string Name { get; }

    /// <summary>
    /// 构造模块标识。
    /// </summary>
    /// <param name="name">规范名；空或空白将被规范为 Empty，调用方应避免。</param>
    [JsonConstructor]
    public ModuleFlag(string name)
    {
        // 决策：不在此抛异常（值对象构造高频），仅做空白归一，
        // 真正的唯一性由 ModuleFlags 常量与注册表重复检测（A6）保证。
        Name = string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim().ToLowerInvariant();
    }

    /// <summary>空标识（未指定），仅用于可选参数默认值与序列化往返。</summary>
    public static ModuleFlag Empty => new(string.Empty);

    /// <summary>判定是否为空标识。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Name);

    /// <summary>以规范名呈现（日志/UI 友好，禁止拼接敏感信息）。</summary>
    public override string ToString() => Name;
}

/// <summary>
/// 已登记模块标识的强类型常量集（开发文档 C1 / X7）。
/// 说明：P0 阶段为代表性预置集合（覆盖各分类），作为 ModuleFlag 词汇表；
///       X7 源生成器后续将基于模块目录/特性生成注册表（ModuleCatalog），
///       本集合提供「已知标识」以支撑编译期引用与契约测试，数量非架构完成度指标。
/// </summary>
public static class ModuleFlags
{
    // WebServer
    /// <summary>Nginx Web 服务器。</summary>
    public static readonly ModuleFlag Nginx = new("nginx");

    /// <summary>Caddy Web 服务器。</summary>
    public static readonly ModuleFlag Caddy = new("caddy");

    /// <summary>Apache HTTP 服务器。</summary>
    public static readonly ModuleFlag Apache = new("apache");

    // Language
    /// <summary>PHP 运行时。</summary>
    public static readonly ModuleFlag Php = new("php");

    /// <summary>Node.js 运行时。</summary>
    public static readonly ModuleFlag Node = new("node");

    /// <summary>Python 运行时。</summary>
    public static readonly ModuleFlag Python = new("python");

    /// <summary>Java 运行时。</summary>
    public static readonly ModuleFlag Java = new("java");

    /// <summary>Go 语言运行时。</summary>
    public static readonly ModuleFlag GoLang = new("golang");

    /// <summary>.NET 运行时。</summary>
    public static readonly ModuleFlag DotNet = new("dotnet");

    /// <summary>Ruby 运行时。</summary>
    public static readonly ModuleFlag Ruby = new("ruby");

    /// <summary>Perl 运行时（demo language）。</summary>
    public static readonly ModuleFlag Perl = new("perl");

    /// <summary>Zig 工具链（demo language）。</summary>
    public static readonly ModuleFlag Zig = new("zig");

    /// <summary>Erlang/OTP 运行时（demo language）。</summary>
    public static readonly ModuleFlag Erlang = new("erlang");

    /// <summary>Bun JavaScript 运行时（demo language）。</summary>
    public static readonly ModuleFlag Bun = new("bun");

    /// <summary>Deno JavaScript/TypeScript 运行时（demo language）。</summary>
    public static readonly ModuleFlag Deno = new("deno");

    /// <summary>Rust 工具链（demo language）。</summary>
    public static readonly ModuleFlag Rust = new("rust");

    /// <summary>Flutter SDK（demo language）。</summary>
    public static readonly ModuleFlag Flutter = new("flutter");

    /// <summary>Gradle 构建工具（demo language）。</summary>
    public static readonly ModuleFlag Gradle = new("gradle");

    /// <summary>Swoole CLI（PHP 常驻运行时工具链，demo language）。</summary>
    public static readonly ModuleFlag SwooleCli = new("swoole-cli");

    /// <summary>Cloudflare 隧道客户端（demo networkTunnel）。</summary>
    public static readonly ModuleFlag Cloudflared = new("cloudflared");

    /// <summary>CliproxyAPI AI 代理服务（demo ai）。</summary>
    public static readonly ModuleFlag CliproxyApi = new("cliproxyapi");

    /// <summary>HttpServe 静态文件服务器（demo webServer）。</summary>
    public static readonly ModuleFlag HttpServer = new("httpserver");

    /// <summary>RoadRunner PHP 应用服务器（demo language）。</summary>
    public static readonly ModuleFlag RoadRunner = new("roadrunner");

    /// <summary>Temporal 工作流服务端（demo serviceGovernance）。</summary>
    public static readonly ModuleFlag Temporal = new("temporal");

    /// <summary>Temporal 命令行工具（demo serviceGovernance）。</summary>
    public static readonly ModuleFlag TemporalCli = new("temporalcli");

    /// <summary>FtpSrv 轻量 FTP 服务器（demo ftpServer）。</summary>
    public static readonly ModuleFlag FtpSrv = new("ftpsrv");

    /// <summary>Numa DNS 服务（demo dnsServer）。</summary>
    public static readonly ModuleFlag Numa = new("numa");

    /// <summary>n8n 工作流自动化服务（demo ai）。</summary>
    public static readonly ModuleFlag N8N = new("n8n");

    /// <summary>MkCert 本地证书工具（demo site 归类的 CLI 工具）。</summary>
    public static readonly ModuleFlag Mkcert = new("mkcert");

    /// <summary>Claude Code 编码助手 CLI（demo aiCoding）。</summary>
    public static readonly ModuleFlag ClaudeCode = new("claudecode");

    /// <summary>OpenAI Codex CLI（demo aiCoding）。</summary>
    public static readonly ModuleFlag Codex = new("codex");

    /// <summary>Kimi CLI 编码助手（demo aiCoding）。</summary>
    public static readonly ModuleFlag Kimi = new("kimi");

    /// <summary>OpenCode 编码助手（demo aiCoding）。</summary>
    public static readonly ModuleFlag OpenCode = new("opencode");

    /// <summary>Antigravity 编码助手（demo aiCoding）。</summary>
    public static readonly ModuleFlag Antigravity = new("antigravity");

    /// <summary>GitHub Copilot CLI（demo aiCoding）。</summary>
    public static readonly ModuleFlag CopilotCli = new("copilotcli");

    /// <summary>Hermes AI 工具（demo ai，isService=false）。</summary>
    public static readonly ModuleFlag Hermes = new("hermes");

    // DataBaseServer
    /// <summary>MySQL 数据库服务器。</summary>
    public static readonly ModuleFlag Mysql = new("mysql");

    /// <summary>MariaDB 数据库服务器。</summary>
    public static readonly ModuleFlag MariaDB = new("mariadb");

    /// <summary>PostgreSQL 数据库服务器。</summary>
    public static readonly ModuleFlag PostgreSQL = new("postgresql");

    /// <summary>MongoDB 文档数据库。</summary>
    public static readonly ModuleFlag Mongodb = new("mongodb");

    /// <summary>ClickHouse 列式数据库。</summary>
    public static readonly ModuleFlag ClickHouse = new("clickhouse");

    /// <summary>Neo4j 图数据库（demo dataBaseServer）。</summary>
    public static readonly ModuleFlag Neo4j = new("neo4j");

    // CacheAndQueue
    /// <summary>Redis 缓存与数据结构存储。</summary>
    public static readonly ModuleFlag Redis = new("redis");

    /// <summary>Memcached 缓存。</summary>
    public static readonly ModuleFlag Memcached = new("memcached");

    /// <summary>RabbitMQ 消息队列。</summary>
    public static readonly ModuleFlag RabbitMQ = new("rabbitmq");

    // ObjectStorage
    /// <summary>MinIO 对象存储。</summary>
    public static readonly ModuleFlag Minio = new("minio");

    /// <summary>RustFS S3 兼容对象存储（demo objectStorage）。</summary>
    public static readonly ModuleFlag Rustfs = new("rustfs");

    // SearchEngine
    /// <summary>Elasticsearch 搜索引擎。</summary>
    public static readonly ModuleFlag Elasticsearch = new("elasticsearch");

    /// <summary>Solr 搜索引擎。</summary>
    public static readonly ModuleFlag Solr = new("solr");

    // ServiceGovernance
    /// <summary>Nacos 服务发现与配置。</summary>
    public static readonly ModuleFlag Nacos = new("nacos");

    /// <summary>Consul 服务网格。</summary>
    public static readonly ModuleFlag Consul = new("consul");

    /// <summary>Etcd 分布式键值存储（demo serviceGovernance）。</summary>
    public static readonly ModuleFlag Etcd = new("etcd");

    /// <summary>Typesense 搜索引擎（demo searchEngine）。</summary>
    public static readonly ModuleFlag Typesense = new("typesense");

    /// <summary>ZincSearch 轻量搜索引擎（demo searchEngine）。</summary>
    public static readonly ModuleFlag ZincSearch = new("zincsearch");

    /// <summary>Qdrant 向量数据库（demo dataBaseServer）。</summary>
    public static readonly ModuleFlag Qdrant = new("qdrant");

    // ContainerRuntime
    /// <summary>Docker 容器运行时。</summary>
    public static readonly ModuleFlag Docker = new("docker");

    /// <summary>Podman 容器运行时。</summary>
    public static readonly ModuleFlag Podman = new("podman");

    // NetworkTunnel
    /// <summary>frp 客户端隧道。</summary>
    public static readonly ModuleFlag Frpc = new("frpc");

    /// <summary>frp 服务端隧道。</summary>
    public static readonly ModuleFlag Frps = new("frps");

    // Ai
    /// <summary>Ollama 本地大模型运行时。</summary>
    public static readonly ModuleFlag Ollama = new("ollama");

    // EmailServer
    /// <summary>Mailpit 邮件测试服务器。</summary>
    public static readonly ModuleFlag Mailpit = new("mailpit");

    // DnsServer
    /// <summary>AdGuardHome DNS 服务。</summary>
    public static readonly ModuleFlag AdGuardHome = new("adguardhome");

    // FtpServer
    /// <summary>Pure-FTPd FTP 服务器。</summary>
    public static readonly ModuleFlag PureFtpd = new("pureftpd");

    // Console
    /// <summary>Git 版本控制（工具型）。</summary>
    public static readonly ModuleFlag Git = new("git");

    /// <summary>Composer PHP 依赖管理（工具型）。</summary>
    public static readonly ModuleFlag Composer = new("composer");

    // Other
    /// <summary>EMQX MQTT 消息服务器。</summary>
    public static readonly ModuleFlag Emqx = new("emqx");

    /// <summary>Tomcat Java Servlet 容器。</summary>
    public static readonly ModuleFlag Tomcat = new("tomcat");

    /// <summary>FrankenPHP PHP 应用服务器。</summary>
    public static readonly ModuleFlag FrankenPHP = new("frankenphp");

    /// <summary>MeiliSearch 搜索引擎。</summary>
    public static readonly ModuleFlag MeiliSearch = new("meilisearch");

    /// <summary>获取全部预置标识（供注册表初始化与契约测试使用）。</summary>
    public static IReadOnlyList<ModuleFlag> All { get; } =
    [
        Nginx, Caddy, Apache, Php, Node, Python, Java, GoLang, DotNet, Ruby,
        Bun, Deno, Rust, Perl, Zig, Erlang, Flutter, Gradle, SwooleCli, RoadRunner,
        Mysql, MariaDB, PostgreSQL, Mongodb, ClickHouse, Neo4j, Qdrant, Redis, Memcached, RabbitMQ,
        Minio, Rustfs, Elasticsearch, Solr, Typesense, ZincSearch, Nacos, Consul, Etcd, Docker, Podman, Frpc, Frps,
        Ollama, Mailpit, AdGuardHome, PureFtpd, Git, Composer, Emqx,
        Mkcert, ClaudeCode, Codex, Kimi, OpenCode, Antigravity, CopilotCli, Hermes,
        Cloudflared, CliproxyApi, HttpServer, Temporal, TemporalCli, FtpSrv, Numa, N8N,
        Tomcat, FrankenPHP, MeiliSearch,
    ];
}
