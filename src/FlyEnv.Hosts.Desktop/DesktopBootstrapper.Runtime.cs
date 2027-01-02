using System.Collections.Concurrent;
using System.Globalization;
using System.Threading;
using FlyEnv.Application;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Terminal;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Application.Ipc;
using FlyEnv.Application.Json;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Monitoring;
using FlyEnv.Application.Orchestration;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Registry;
using FlyEnv.Application.Sites;
using FlyEnv.Application.Snapshot;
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
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Sites;
using FlyEnv.Infrastructure.Storage;
using FlyEnv.Ipc.Protocol;
using FlyEnv.Modules.Contributions;
using FlyEnv.Modules.Generated;
using Serilog;

namespace FlyEnv.Hosts.Desktop;

/// <summary>
/// 桌面宿主组合根——运行时公共面分部：组合根只读属性（UI/CLI 数据面入口）、
/// StartAsync（单实例锁/IPC/后台循环/对账装载）与 ShutdownAsync（确定性关停）。
/// 装配（字段与构造）见主文件；对账循环见 Reconcile 分部。
/// </summary>
public sealed partial class DesktopBootstrapper
{
    /// <summary>生命周期协调器（A3 仲裁入口，UI/CLI/MCP 经此启停服务）。</summary>
    public ILifecycleCoordinator Lifecycle => _lifecycle;

    /// <summary>模块注册表（A6；UI 分组侧边栏/模块主视图装配，P8）。</summary>
    public IModuleRegistry Registry => _catalog;

    /// <summary>已注册模块标识名（供 UI 列表占位）。</summary>
    public IReadOnlyList<string> RegisteredModules => _catalog.All.Select(d => d.Flag.Name).ToArray();

    /// <summary>已注册模块描述符（P8 分组侧边栏数据源；含 Category/UI 元数据）。</summary>
    public IReadOnlyList<ModuleDescriptor> RegisteredDescriptors => _catalog.All;

    /// <summary>自定义模块目录（customer-modules.json 加载结果；页面装配据此解析定义）。</summary>
    public CustomerModuleCatalog CustomerModules => _customerModules;

    /// <summary>自定义模块运行时（一次性执行 / 受管服务启停）。</summary>
    public CustomerModuleRuntime CustomerRuntime => _customerRuntime;

    /// <summary>内嵌终端会话工厂（XTerm 类交互执行；stdin 保持可写）。</summary>
    public TerminalSessionFactory Terminal => _terminal;

    /// <summary>路径配置（R3；设置页日志目录/全局配置路径）。</summary>
    public IPathConfiguration Paths => _paths;

    /// <summary>软件包管理器（UI 组合根注入，P5 依赖倒置）。</summary>
    public PackageManager PackageManager => _packages.Manager;

    /// <summary>当前平台信息（UI 组合根注入）。</summary>
    public IPlatformInfo Platform => _packages.Platform;

    /// <summary>事件总线（X4 服务管理页状态灯订阅 ServiceStatusChanged）。</summary>
    public IEventBus Events => _events;

    /// <summary>包索引存储（X4 服务管理页已安装版本查询）。</summary>
    public IPackageStore Store => _packages.Store;

    /// <summary>日志目录（R3；X4 服务管理页日志入口）。</summary>
    public string LogsDir => _paths.LogsDir;

    /// <summary>站点协调器（A15；UI/MCP 站点管理入口）。</summary>
    public SiteCoordinator Sites => _sites;

    /// <summary>隧道协调器（A15 / P4 结转；cloudflared 托管入口）。</summary>
    public TunnelCoordinator Tunnels => _tunnels;

    /// <summary>监控编排器（A7；X4 诊断中心数据面入口）。</summary>
    public MonitoringOrchestrator Monitoring => _monitoring;

    /// <summary>指标环形缓冲（I6；X4 诊断中心内存曲线数据源）。</summary>
    public RingBufferMetricsStore Ring => _ring;

    /// <summary>审计查询（A9；X4 审计查看页数据面）。</summary>
    public IAuditQuery AuditQuery => _auditQuery;

    /// <summary>更新编排（A8；L0 配置热更与 L1 资产替换入口，UI/MCP 调用）。</summary>
    public UpdateOrchestrator Updates => _updates;

    /// <summary>后台任务登记表（宿主内部长任务须经此登记，FLY1002/1003；关停时统一取消）。</summary>
    public IBackgroundTaskRegistry BackgroundTasks => _registry;

    /// <summary>
    /// 启动组合根：单实例锁 → 配置日志 → 启动 IPC 服务器 → 拉起 ModuleHost → 启动对账循环。
    /// </summary>
    /// <param name="ct">取消令牌（关停）。</param>
    /// <returns>true=启动成功（首次实例）；false=已有实例运行（单实例锁冲突）。</returns>
    public async Task<bool> StartAsync(CancellationToken ct)
    {
        // 单实例锁跟随管道名：提权重启用独立管道（--pipe flyenv.desktop.elevated-<guid>），
        // 若互斥名固定，新实例会被旧实例挡回，而旧实例随后按约定退出——
        // 表现为"点以管理员身份重启，应用直接消失"。同一管道名才代表同一个实例域。
        // 默认管道保留原名，兼容同机仍在运行的旧版本。
        var mutexName = _options.PipeName == "flyenv.desktop"
            ? "Global\\FlyEnv.Desktop"
            : "Global\\FlyEnv.Desktop." + _options.PipeName;
        _singleInstance = new Mutex(true, mutexName, out var createdNew);
        if (!createdNew)
            return false;

        // 启动 IPC 服务器（长循环，经登记后台任务运行，满足 FLY1003）。
        _ = _registry.RunTrackedAsync(c => _router.AcceptAsync(c), "desktop-ipc", _serverCts.Token);

        // ponytail: 桌面外壳不预拉后台 ModuleHost——服务启停由 LifecycleCoordinator 在本进程
        // 直接经 CommandExecutionService 拉服务子进程完成，零服务执行的 declarative 空宿主
        // 只是无用后台 .NET 进程（每次启动多一个，退出不净还会累积）。IPC 服务器仍开启，
        // 未来微内核/外部宿主握手时复用 _moduleHostToken 鉴权（P3 落到多宿主再按需拉起）。

        // 启动对账循环（孤儿清扫 + 心跳映射）。
        _ = _registry.RunTrackedAsync(c => ReconcileLoopAsync(c), "desktop-reconcile", _serverCts.Token);

        // 启动监控调度循环（A7：探活 + 聚合 + 指标入环；未运行服务零开销）。
        _ = _registry.RunTrackedAsync(c => _monitoring.RunAsync(c), "desktop-monitoring", _serverCts.Token);

        // 启动看门狗调度循环（A12：到期重启执行 + 内存阈值扫描；无告警零处置）。
        _ = _registry.RunTrackedAsync(c => _watchdog.RunAsync(c), "desktop-watchdog", _serverCts.Token);

        // 启动日志激增监控循环（P4 结转 #6：tail 聚合 + logSurge 告警；未运行服务零开销）。
        _ = _registry.RunTrackedAsync(c => _logSurge.RunAsync(c), "desktop-logsurge", _serverCts.Token);

        // 加载平台档案索引（A3 启停命令渲染依赖；异步加载避免构造期阻塞）。
        await _profiles.LoadAsync(ct).ConfigureAwait(false);
        // A8 配置快照装载（P5 步骤 1）：期望配置（含重启后生效的键）进快照；
        // 缺失/损坏回退空配置（I10 不阻塞启动）。
        await _updates.LoadPersistedAsync(ct).ConfigureAwait(false);
        // H1 消费 restart-pending（P7 步骤 5）：核心替换已在 ApplyL4 原子完成，
        // 此处清标记并沿用新版本（返回版本供宿主重开决策；无待定 no-op）。
        var pendingCore = await _updates.ConsumeRestartPendingAsync(ct).ConfigureAwait(false);
        if (pendingCore is not null)
            Log.Information("核心更新重启待定已消费：运行 {Version}", pendingCore);
        // A11 启动对账：恢复存活进程的运行态，清理孤儿 PID 文件。
        var recon = await _lifecycle.ReconcileAsync(ct).ConfigureAwait(false);
        Log.Information("运行态对账：恢复 {Adopted}，清理 {Cleaned}", recon.Adopted, recon.Cleaned);
        return true;
    }

    /// <summary>确定性关停：下发 drain → 回收宿主 → 取消全部后台任务 → 等待 → 释放锁。</summary>
    public async Task ShutdownAsync()
    {
        try
        {
            // 优雅回收所有 ModuleHost（下发 drain 指令）。
            await _router.BroadcastAsync(MessageKind.Control, new ControlCommand { Command = "drain" }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception) { /* 连接可能已关闭，忽略 */ }

        foreach (var host in _orchestrator.ActiveHosts())
            try { await _orchestrator.DrainAsync(host, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception) { /* 忽略单宿主回收异常 */ }

        await _registry.CancelAllAsync().ConfigureAwait(false);
        await _registry.WaitAllAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        _serverCts.Cancel();
        // 取消事件订阅（循环已由 registry 取消；订阅不取消则 EventBus 读循环一直持有实例）。
        _logSurge.Dispose();
        _monitoring.Dispose();
        _watchdog.Dispose();
        await _router.DisposeAsync().ConfigureAwait(false);
        _packages.Dispose();
        if (_singleInstance is not null)
        {
            try { _singleInstance.ReleaseMutex(); } catch (Exception) { /* 忽略重复释放 */ }
            _singleInstance.Dispose();
            _singleInstance = null;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_serverCts.IsCancellationRequested == false)
            await ShutdownAsync().ConfigureAwait(false);
        _serverCts.Dispose();
        GC.SuppressFinalize(this);
    }
}
