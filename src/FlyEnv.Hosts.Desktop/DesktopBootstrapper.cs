using System.Collections.Concurrent;
using System.Globalization;
using System.Threading;
using FlyEnv.Application;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Execution;
using FlyEnv.Application.Events;
using FlyEnv.Application.Ipc;
using FlyEnv.Application.Json;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Lifecycle.Preparers;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Monitoring;
using FlyEnv.Application.Notifications;
using FlyEnv.Application.Orchestration;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Registry;
using FlyEnv.Application.Sites;
using FlyEnv.Application.Snapshot;
using FlyEnv.Application.Terminal;
using FlyEnv.Application.Updates;
using FlyEnv.Application.Watchdog;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Monitoring;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Privileges;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Sites;
using FlyEnv.Infrastructure.Storage;
using FlyEnv.Ipc.Protocol;
using FlyEnv.Modules.Contributions;
using FlyEnv.Modules.Generated;
using Serilog;

namespace FlyEnv.Hosts.Desktop;

/// <summary>
/// 桌面宿主组合根（开发文档 H1 / 架构 §12）。
/// 负责：单实例锁 → DI 装配（I 实现绑 A 接口）→ 启动 IPC 服务器 →
/// 拉起 ModuleHost → 对账（孤儿清扫）→ 确定性关停。
/// 不依赖 Avalonia，可在无显示环境（集成测试）中直接驱动，验证 H1+H3+IPC 全链路。
/// </summary>
public sealed partial class DesktopBootstrapper : IAsyncDisposable
{
    private readonly DesktopOptions _options;
    private readonly IPathConfiguration _paths;
    private readonly ICommandExecutor _executor;

    /// <summary>命令执行器（共享实例：参数数组、不经 shell；FLY-RED-4）。</summary>
    public ICommandExecutor Executor => _executor;
    private readonly IBackgroundTaskRegistry _registry;
    private readonly IIpcRouter _router;
    private readonly IModuleHostOrchestrator _orchestrator;
    private readonly ISnapshotCenter _snapshots;
    private readonly IEventBus _events;
    private readonly IModuleRegistry _catalog;
    private readonly CustomerModuleCatalog _customerModules;
    private readonly CustomerModuleRuntime _customerRuntime;
    private readonly TerminalSessionFactory _terminal;
    private readonly IAuditSink _audit;
    private readonly IAuditQuery _auditQuery;
    private readonly PackageComposition _packages;
    private readonly IKeyedLock _keyedLock;
    private readonly PlatformProfileIndex _profiles;
    private readonly ILifecycleCoordinator _lifecycle;
    private readonly SiteCoordinator _sites;
    private readonly TunnelCoordinator _tunnels;
    private readonly MonitoringOrchestrator _monitoring;
    private readonly WatchdogOrchestrator _watchdog;
    private readonly LogSurgeMonitor _logSurge;
    private readonly UpdateOrchestrator _updates;
    private readonly RingBufferMetricsStore _ring;
    private readonly ILogger _logger;
    private readonly string _moduleHostToken;
    private readonly CancellationTokenSource _serverCts = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _heartbeats = new();
    private readonly ConcurrentDictionary<string, bool> _heartbeatStreams = new();
    private Mutex? _singleInstance;

    /// <summary>构造组合根（手动 DI，无第三方容器，遵循 P12 复用优先）。</summary>
    /// <param name="options">组合选项（路径/管道/ModuleHost 启动参数）。</param>
    public DesktopBootstrapper(DesktopOptions? options = null)
    {
        _options = options ?? new DesktopOptions();
        _paths = new PathConfiguration(_options.RunPath);
        _executor = new CommandExecutionService();
        _registry = new BackgroundTaskRegistry();
        _moduleHostToken = Guid.NewGuid().ToString("N");

        // 写 helper.token 供 Helper 一次性令牌校验（H4 对等校验）。
        var helperToken = Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(_paths.RunPath, "helper.token"), helperToken);

        // IPC 鉴权：仅接受携带正确一次性令牌的 ModuleHost 握手（A2 / I4 接入点）。
        var auth = new TokenIpcAuth(t => t == _moduleHostToken);
        _router = new IpcRouter(_options.PipeName, _registry, auth);

        // 宿主启动方式：部署包用同目录的原生 exe（AOT），开发期退化到 dotnet + dll。
        // 判据集中在 ModuleHostLaunch：这条路径没有编译期信号，写错了只会在发布后表现为
        // 「装好了但模块全起不来」（用户机器没装 .NET 时）。
        var hostLaunch = ModuleHostLaunch.Resolve(AppContext.BaseDirectory, File.Exists);
        var hostArgs = _options.ModuleHostArgumentPrefix.Count == 0
            ? hostLaunch.Arguments.ToArray()
            : _options.ModuleHostArgumentPrefix.ToArray();

        _snapshots = new SnapshotCenter();
        _catalog = new ModuleCatalog(ModuleCatalogGenerated.GeneratedModules());

        // 日志级别：DEBUG 构建落到 Debug（接口调用/包管理链路诊断日志可见）；Release 保持 Information。
#if DEBUG
        var logger = LoggingBootstrapper.Configure(_paths.LogsDir, Serilog.Events.LogEventLevel.Debug);
#else
        var logger = LoggingBootstrapper.Configure(_paths.LogsDir);
#endif
        Log.Logger = logger;
        _logger = logger;

        // 自定义模块（用户声明，customer-modules.json）：必须在装配侧栏/页面之前注册进注册表，
        // 下游（MainViewModel 分组 / PageRegistrar 页面）即可自动包含，无需动态刷新路径。
        // 与官方模块同名者跳过（用户配置错误不应拖垮启动）。
        _customerModules = CustomerModuleCatalog.Load(_paths.Resolve(CustomerModuleStore.FileName));
        var customerConflicts = _customerModules.RegisterInto(_catalog);
        // 提权服务：仅 Windows 提供单次提权（runas + 一次性 helper）；
        // 其他平台给 UnsupportedElevationService，让 isSudo 项返回可读错误而不是静默降级。
        // 注入审计 sink 放到下面 _audit 就绪之后（构造顺序：审计实例先建，再建运行时）。
        // 终端宿主与命令执行器共用"参数数组、不经 shell"的约束（FLY-RED-4）；
        // 区别只在 stdin 保持打开，故单独一个宿主实例（无共享可变状态，可并存）。
        _terminal = new TerminalSessionFactory(new InteractiveProcessHost());
        if (_customerModules.FileExists)
        {
            logger.Information(
                "[customer-modules] 已加载 {Count} 个自定义模块（跳过冲突 {Conflicts}，问题条目 {Issues}）",
                _customerModules.All.Count,
                customerConflicts.Count,
                _customerModules.Issues.Count);
        }
        if (_customerModules.LoadError.Length > 0)
            logger.Warning("[customer-modules] 定义文件不可用：{Error}", _customerModules.LoadError);

        _events = new EventBus(logger, _registry);
        // 决策：审计实例同时实现 IAuditSink（写）与 IAuditQuery（读，P4 步骤 5），
        // 按接口分别持有（ISP）：写消费方不感知查询能力。
        var auditStore = new AuditStore(Path.Combine(_paths.LogsDir, AuditStore.DefaultFileName));
        _audit = auditStore;
        _auditQuery = auditStore;

        // 自定义模块运行时：isSudo 走提权通道，且每次提权都写一条 Privilege 审计（A9 六类之一）。
        _customerRuntime = new CustomerModuleRuntime(_executor, CreateElevationService(), _audit);

        // ModuleHost 编排（A1 + P4 结转 #5）：宿主内存采集面 RSS 读 ProcTreeMetricsCollector
        // （与 A7 同数据面）；超限 → 优雅排空重启（512MB 阈值；0 可禁用）。
        // ponytail: 单宿主拓扑全局阈值，配置面随 A12 扩展。
        var hostMetrics = new ProcTreeMetricsCollector();
        _orchestrator = new ModuleHostOrchestrator(_executor, new ModuleHostOptions
        {
            ExecutablePath = string.IsNullOrEmpty(_options.ModuleHostExecutable)
                ? hostLaunch.Executable
                : _options.ModuleHostExecutable,
            ArgumentPrefix = hostArgs,
            MemoryLimitBytes = 512L * 1024 * 1024,
            // drain 通知走 IPC 广播（宿主停接新任务、完成在途后退出；等待超时强杀兜底）。
            RequestDrain = ct => _router.BroadcastAsync(MessageKind.Control, new ControlCommand { Command = "drain" }, ct),
        },
        async (pid, ct) => (await hostMetrics.CollectTreeAsync(pid, ct).ConfigureAwait(false))?.RssBytes,
        _audit);

        // 本地通知通道（安装完成/失败、服务暂停/恢复）：事件给 UI 弹提示，JSONL 落盘供事后核对。
        var notifier = new UserNotifier(_paths, _events, logger);

        // 软件包管理装配（与 CLI 共用 PackageComposition，P12 复用）。
        // 本地源兜底：downloads 目录注册为 LocalDir 源（离线链路：本地 zip → file:// → 本地拷贝 → 解压安装）。
        // 线上 OneEnv API 不可达时，包管理仍能列出/安装本地已有的服务包（需求：支持加载本地服务包）。
        _packages = PackageComposition.Build(_paths, _events, new[]
        {
            new FlyEnv.Core.PackageContracts.CustomSourceConfig
            {
                SourceId = "local.dir",
                Kind = FlyEnv.Core.ExtensionContracts.PackageSourceKind.LocalDir,
                LocalDir = _paths.DownloadsDir,
            },
        }, notifier: notifier);

        // 生命周期协调装配（A3）：单飞锁 + 档案索引 + 协调器。
        // 决策：KeyedLock/PlatformProfileIndex 在构造期创建（快，无 IO），
        // 档案加载在 StartAsync 异步完成（避免构造期 await，FLY1001）。
        _keyedLock = new KeyedLock();
        _profiles = new PlatformProfileIndex(Path.Combine(AppContext.BaseDirectory, "Profiles"));
        // 环境注入注册表（I5）：灌入官方模块贡献表，供协调器启动时渲染 PATH。
        var envContributions = new EnvironmentContributionRegistry();
        envContributions.Register(ModuleEnvironmentContributions.All);
        // 运行态存储（A11）：PID 文件持久化，启动对账用。
        var runtimeStore = new RuntimeStore(_paths);
        _lifecycle = new LifecycleCoordinator(
            _keyedLock, _events, _executor, _packages.Store, _profiles, envContributions, runtimeStore, _packages.Platform, logger,
            _paths.Resolve("shims"), livenessWindow: null, preparers:
            [
                // 与 CLI 同构：模块启动前置准备（nginx vhost include / php.ini / mysql 初始化）。
                new NginxStartPreparer(_paths.Resolve("vhost"), logger),
                new ApacheStartPreparer(logger),
                new PhpStartPreparer(logger),
                new MysqlStartPreparer(_executor, logger),
                new MariadbStartPreparer(_executor, logger),
                new MongodbStartPreparer(logger),
                new EnsureDirectoryStartPreparer("rustfs", logger, "data"),
                // minio 的启动参数是 `server {root}/data`：目录不存在时它直接拒绝启动。
                // 与 rustfs 同一类问题（数据目录必须预先存在），所以用同一个准备器。
                new EnsureDirectoryStartPreparer("minio", logger, "data"),
                new ElasticsearchStartPreparer(logger),
                new TemporalStartPreparer(logger),
                new PostgresStartPreparer(_executor, logger),
                new CaddyfileStartPreparer("caddy", logger),
                new CaddyfileStartPreparer("frankenphp", logger),
            ],
            // 暂停/恢复：跨平台进程挂起（Windows NtSuspendProcess / Unix SIGSTOP）。
            suspender: new ProcessSuspender(),
            notifier: notifier,
            // 端口特权门禁（Linux rootless）：判定当前身份能否绑定档案声明的 80/443/53/21，
            // 不足时给出 setcap 一次性授权命令（Windows/macOS 上恒为"不判定"）。
            portPrivileges: new LinuxPortPrivilegeProbe(_executor));

        // 站点协调器装配（A15，与 CLI 同构）：hosts + 证书 + 网关（nginx -t/reload）+ 审计 + vhost 根。
        var siteStore = new SiteStore(_paths.Resolve("sites.json"));
        var gateway = new WebServerGateway(_keyedLock, _executor, _lifecycle, _profiles, _packages.Platform, logger);
        _sites = new SiteCoordinator(
            _keyedLock, _events, siteStore,
            new HostsFileService(), new CertificateService(), gateway,
            _audit, _paths.Resolve("vhost"), logger);

        // 隧道协调器（A15 / P4 结转）：cloudflared 托管（tunnel:{site} 单飞）。
        _tunnels = new TunnelCoordinator(_keyedLock, _executor, siteStore, logger);

        // 指标环形缓冲（I6）：A7 采集入环，A12 内存阈值读环——两编排器共享同一数据面；
        // X4 诊断中心内存曲线同源（组合根暴露 Ring 供 UI Slice 查询）。
        var ring = new RingBufferMetricsStore();
        _ring = ring;

        // 监控编排器（A7 / P4 步骤 2）：三层探活 + 聚合 + 告警路由；
        // 订阅状态事件建计划（未运行零开销），常驻循环在 StartAsync 经 registry 拉起。
        _monitoring = new MonitoringOrchestrator(
            _events, _audit, _lifecycle, new ProcTreeMetricsCollector(), ring, logger);

        // M1 探活补齐（P4 步骤 4）：官方模块 L3 协议探活目录注册（M1.3 探活列）；
        // 未收录模块（语言运行时/工具型/自定义）自动降级 L1+L2（验收 9）。
        foreach (var probe in FlyEnv.Infrastructure.Network.ModuleL3Probes.All)
            _monitoring.RegisterL3(probe.Flag, probe.Probe);

        // 看门狗（A12 / P4 步骤 3）：策略矩阵 + 处置；订阅 A7/对账告警分发，
        // 重启必走 A3 仲裁（service:{flag} 单飞），常驻循环在 StartAsync 经 registry 拉起。
        _watchdog = new WatchdogOrchestrator(_events, _audit, _lifecycle, ring, logger);

        // 日志激增监控（P4 结转 #6 / P5 步骤 0）：tail 聚合 → logSurge 告警 + 审计。
        // 日志文件约定：{logs}/{module}/*.log 取最新（无目录=该模块不监控；审计文件平铺不误配）。
        // ponytail: 目录约定先行；A3 落实按模块写日志时自然对齐。
        _logSurge = new LogSurgeMonitor(_events, _audit, logger, ResolveModuleLogFile);

        // 更新编排（A8 / P5 步骤 1）：L0 配置热更（快照 CAS + 广播 + config.json 持久化）
        // 与 L1 资产原子替换（staging 切换 + 失败回滚）；配置快照在 StartAsync 装载。
        _updates = new UpdateOrchestrator(_snapshots, _events, _audit, _paths,
            new AtomicFileStore(ApplicationJsonContext.Default),
            core: new FileSystemCoreUpdater(_paths));
    }

    // 提权服务选择：只有 Windows 具备"单次命令提权"的系统机制（runas/UAC）；
    // 其他平台返回 UnsupportedElevationService —— 让 isSudo 项给出明确错误，而不是假装执行。
    private static IElevationService CreateElevationService()
        => OperatingSystem.IsWindows()
            ? new WindowsElevationService()
            : new UnsupportedElevationService();
}

/// <summary>组合根选项（H1）。</summary>
public sealed record DesktopOptions
{
    /// <summary>运行目录（路径配置 R3；默认当前基目录）。</summary>
    public string RunPath { get; init; } = AppContext.BaseDirectory;

    /// <summary>IPC 管道名（Desktop 监听名）。</summary>
    public string PipeName { get; init; } = "flyenv.desktop";

    /// <summary>
    /// ModuleHost 可执行文件覆盖值（空=自动解析：同目录原生 exe 优先，否则 dotnet + dll）。
    /// 只有测试/特殊部署需要显式指定。
    /// </summary>
    public string ModuleHostExecutable { get; init; } = string.Empty;

    /// <summary>插在引擎参数前的参数前缀（开发期为 ModuleHost dll 路径）。</summary>
    public IReadOnlyList<string> ModuleHostArgumentPrefix { get; init; } = Array.Empty<string>();

    /// <summary>声明式 manifest 路径（可空）。</summary>
    public string ManifestPath { get; init; } = string.Empty;
}