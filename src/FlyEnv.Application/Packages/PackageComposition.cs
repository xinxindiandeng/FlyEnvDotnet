using System.Net.Http;
using FlyEnv.Application.Events;
using FlyEnv.Application.Packages.Sweep;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.Json;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Infrastructure.Compression;
using FlyEnv.Infrastructure.Download;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Security;
using FlyEnv.Infrastructure.Sources;
using FlyEnv.Infrastructure.Storage;

namespace FlyEnv.Application.Packages;

/// <summary>
/// 软件包管理装配工厂（X6 / 组合根复用，编程规范 P12 复用优先）。
/// 集中构造 PackageManager 及其全部依赖（下载/校验/存储/解压/源/平台），
/// 桌面宿主（H1）与 CLI（X6）共用同一装配，避免重复接线、保证行为一致。
/// 事件总线由宿主构造并持有（订阅循环经后台任务登记，满足 FLY1003），本工厂复用之。
/// </summary>
public sealed class PackageComposition : IDisposable
{
    private readonly HttpClient _http;
    private readonly SourceRegistry _sourceRegistry;

    /// <summary>软件包管理器（编排下载→校验→解压→登记）。</summary>
    public PackageManager Manager { get; }

    /// <summary>包目录对账器（A11：扫描 modules → 修正 PackageIndex）。</summary>
    public PackageReconciler Reconciler { get; }

    /// <summary>事件总线（复用宿主实例，供上层订阅包事件）。</summary>
    public IEventBus Events { get; }

    /// <summary>当前平台信息探测（I 层 RuntimeInformation 实现）。</summary>
    public IPlatformInfo Platform { get; }

    /// <summary>包索引存储（供生命周期协调器查询已安装包，A3 包→服务联动）。</summary>
    public IPackageStore Store { get; }

    /// <summary>源注册表（内置 OneEnv + 自定义源）。</summary>
    public ISourceRegistry Registry => _sourceRegistry;

    /// <summary>包体积探针（商店全量遍历按体积分批用；与下载共用同一 HttpClient）。</summary>
    public IPackageSizeProbe SizeProbe { get; }

    // 私有构造，经 Build 创建；持有具体 SourceRegistry 以支持只读枚举。
    private PackageComposition(
        HttpClient http,
        SourceRegistry sourceRegistry,
        PackageManager manager,
        PackageReconciler reconciler,
        IPackageStore store,
        IEventBus events,
        IPlatformInfo platform,
        IPackageSizeProbe sizeProbe)
    {
        _http = http;
        _sourceRegistry = sourceRegistry;
        Manager = manager;
        Reconciler = reconciler;
        Store = store;
        Events = events;
        Platform = platform;
        SizeProbe = sizeProbe;
    }

    /// <summary>
    /// 装配软件包管理能力。
    /// </summary>
    /// <param name="paths">路径配置（I3：下载/模块目录）。</param>
    /// <param name="events">事件总线（由宿主构造并持有）。</param>
    /// <param name="customSources">自定义源配置（声明式）；null/空=仅内置源。</param>
    /// <param name="extensionRepos">扩展仓库配置（X2）；null/空=不接入扩展仓库。</param>
    /// <param name="builtinSource">内置源（null=默认 OneEnvSource 在线源；测试注入空源实现纯离线 LocalDir 链路，防网络可达性污染断言）。</param>
    /// <returns>装配结果（含管理器、平台、源注册表）。</returns>
    public static PackageComposition Build(
        IPathConfiguration paths,
        IEventBus events,
        IEnumerable<CustomSourceConfig>? customSources = null,
        IEnumerable<ExtensionRepositoryConfig>? extensionRepos = null,
        IPackageSource? builtinSource = null,
        IUserNotifier? notifier = null)
    {
        // 决策：共享单一 HttpClient（长生命周期，避免高频新建导致套接字耗尽）。
        var http = new HttpClient();
        var verifier = new DownloadVerifier();
        var download = new DownloadService(http, verifier);
        var diffUpdater = new DiffUpdater(new ManifestDiffProvider(), download, verifier); // ponytail: 清单公钥暂无独立配置，传 null 跳过验签；接入后传 Base64 SPKI 即启用

        // PackageIndex 复用 AtomicFileStore（AOT 安全 JSON，禁 SQLite 反射，P12）。
        var atomic = new AtomicFileStore(FlyEnvJsonContext.Default);
        var indexPath = paths.Resolve(PackageConventions.IndexFileName);
        var store = new PackageStore(atomic, indexPath, FlyEnvJsonContext.Default);

        var extractor = new SafeArchiveExtractor();
        var builtin = builtinSource ?? OneEnvSource.CreateWithFallbacks(http);

        // 运行目录 sources.json：用户声明的备用源（镜像模板/离线清单/本地目录），
        // 与宿主传入的自定义源合并；配置错误只警告，不阻塞启动。
        var fileSources = SourceFileLoader.Load(paths.Resolve(SourceFileLoader.FileName), out var sourcesWarning);
        if (sourcesWarning is not null)
            Serilog.Log.Warning("[pkg] {Warning}", sourcesWarning);
        if (fileSources.Count > 0)
            Serilog.Log.Information("[pkg] sources.json 已加载 {Count} 个备用源", fileSources.Count);

        var allCustom = (customSources ?? Array.Empty<CustomSourceConfig>()).Concat(fileSources).ToArray();
        var sourceRegistry = new SourceRegistry(builtin, allCustom);

        // phpMyAdmin 不在 OneEnv 聚合接口里（实测 app=phpmyadmin → HTTP 400），单独挂一个
        // 内置源；它只回答 phpmyadmin，对其它模块直接返回空。注入自定义内置源（测试用离线桩）时不挂，
        // 避免桩环境下出现真实的网络依赖（P9 纯离线链路）。
        if (builtinSource is null)
        {
            sourceRegistry.Register(new PhpMyAdminSource(http));
            // Node 同理：OneEnv 对 app=node 回 400，但上游是从 nodejs.org 官方索引取版本的。
            sourceRegistry.Register(new NodeDistSource(http));
        }

        // X2 扩展仓库：注册到 SourceRegistry（按 scopes 匹配，内置源优先）。
        if (extensionRepos is not null)
        {
            foreach (var repo in extensionRepos)
                sourceRegistry.Register(new ExtensionRepositorySource(http, repo), repo.Scopes);
        }
        var platform = new DefaultPlatformInfo();

        var manager = new PackageManager(sourceRegistry, download, store, extractor, paths, events, diffUpdater, notifier);
        var reconciler = new PackageReconciler(store, paths, platform);
        return new PackageComposition(
            http, sourceRegistry, manager, reconciler, store, events, platform,
            new HttpPackageSizeProbe(http));
    }

    /// <summary>只读枚举全部已注册源（供 CLI `pkg source` 查看）。</summary>
    /// <returns>源快照。</returns>
    public IReadOnlyList<IPackageSource> ListSources() => _sourceRegistry.ListAll();

    /// <inheritdoc />
    public void Dispose()
    {
        // 释放共享 HttpClient；后台任务登记由宿主统一关停，此处不干预。
        try { _http.Dispose(); }
        catch (Exception) { /* 忽略释放期异常，避免掩盖主流程结果 */ }
        GC.SuppressFinalize(this);
    }
}
