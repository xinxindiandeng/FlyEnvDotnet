using FlyEnv.Application.Ai;
using FlyEnv.Application.Cron;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Ui;
using FlyEnv.Ui.Composition;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Hosts.Desktop;

/// <summary>
/// 桌面 UI 组合结果：外壳上下文 + 须随宿主关停一并释放的长驻服务（cron 轮询）。
/// </summary>
/// <param name="Context">外壳上下文（窗口/导航/页面装配的唯一输入）。</param>
/// <param name="Cron">定时任务服务（宿主关停时先停它，再关组合根）。</param>
public sealed record DesktopShell(ShellContext Context, CronService Cron);

/// <summary>
/// 桌面外壳装配（单一事实源）：VM 树 + ShellContext + 页面注册表。
/// <para>
/// 抽出来的原因：这段装配原先只存在于 <c>Program.Main</c> 里，任何"想离线渲染主窗口"的
/// 工具（截图/集成测试）都只能自己再拼一份 —— 而拼出来的依赖若与线上不同构，
/// 截到的就不是线上界面（截图工具曾因少注 runtime 而出现"按钮整排消失"的假象）。
/// 现在 Program 与工具共用同一份装配，结构差异只能来自数据。
/// </para>
/// </summary>
public static class DesktopComposition
{
    /// <summary>装配外壳（不启动 Avalonia 生命周期；纯 POCO + 惰性页面工厂）。</summary>
    /// <param name="bootstrapper">已构造的组合根（不要求已 StartAsync）。</param>
    /// <param name="launch">启动行为设置快照。</param>
    /// <param name="readFile">读文件委托（缺失返回空对象）。</param>
    /// <param name="writeFile">写文件委托（原子替换）。</param>
    /// <param name="lifecycle">
    /// 生命周期协调器覆盖（默认 null = 用 <c>bootstrapper.Lifecycle</c>）。
    /// <para>
    /// 存在的理由：界面里"服务运行中"的形态（侧栏行尾状态点、折叠态角标、状态栏运行计数）
    /// 只在真有服务在跑时才绘制，而离线渲染工具（tools/FlyEnv.Ui.Shots）不能真起进程，
    /// 于是这些形态长期没有像素证据。允许注入一个**包装**真实协调器的装饰器，
    /// 只改"谁在跑"这一个问答，其余全部转发——装配树因此仍与线上同构。
    /// </para>
    /// <para>
    /// 约束：传进来的实例必须包装 <c>bootstrapper.Lifecycle</c>，不能是另起炉灶的空实现，
    /// 否则同一个"是否在运行"会出现两个事实源（启动/停止的副作用仍会打到真实协调器上）。
    /// 生产调用一律不传。
    /// </para>
    /// </param>
    /// <returns>外壳上下文与需一并释放的长驻服务。</returns>
    public static DesktopShell Build(
        DesktopBootstrapper bootstrapper,
        LaunchSettings launch,
        Func<string, CancellationToken, Task<string>> readFile,
        Func<string, string, CancellationToken, Task> writeFile,
        ILifecycleCoordinator? lifecycle = null)
    {
        var descriptors = bootstrapper.RegisteredDescriptors;
        var modules = bootstrapper.RegisteredModules.Select(n => new ModuleFlag(n)).ToArray();

        // 运行态来源：默认就是组合根那一个；覆盖只用于离线渲染（见 lifecycle 参数说明）。
        var lifecycleSource = lifecycle ?? bootstrapper.Lifecycle;

        // 模块运行态门面：组合根唯一创建，侧栏/外壳/总览/启动组/模块页共用同一实例（P0-2 单一所有者）。
        var moduleRuntime = new ModuleRuntimeStore(lifecycleSource, bootstrapper.Store);

        // 主视图模型（分组侧边栏：按 Category 分组 + 模块项启停/已安装/运行态）。
        var vm = new MainViewModel(descriptors, moduleRuntime, bootstrapper.Events);

        // 外壳视图模型（一键启停/状态栏/托盘命令；生命周期模块列表来自注册表）。
        // 通知订阅：事件在后台线程到达，经 lambda 延迟解析 Dispatcher（组合根早于 Avalonia 生命周期，
        // 与下面 CronViewModel 同一理由——此处只传递"怎么回 UI 线程"）。
        var shell = new ShellViewModel(bootstrapper.Registry, moduleRuntime, descriptors.Count,
            bootstrapper.Events, action => Avalonia.Threading.Dispatcher.UIThread.Post(action));

        // 诊断中心 VM（X4/P4 步骤 5）：健康矩阵绑 A7 聚合查询，曲线绑 I6 环形缓冲切片。
        // 第 5 个参数：运行权限状态。用 lambda（延迟求值）而不是立即取值，理由同 cron 的
        // Dispatcher 注释——组合根在 Avalonia 生命周期启动前跑，这里只传递"怎么查"。
        var diagnostics = new DiagnosticsViewModel(
            modules,
            lifecycleSource,
            bootstrapper.Monitoring.AggregateHealthAsync,
            (flag, lookback) => bootstrapper.Ring.Slice(flag, lookback),
            () => bootstrapper.CustomerRuntime.ElevationStatus);

        // 审计查询 VM（A9）：IAuditQuery 窄接口读侧 + 注册模块全集做过滤选项。
        var audit = new AuditQueryViewModel(bootstrapper.AuditQuery, bootstrapper.RegisteredModules);

        // 设置 VM（P8 界面 08）：主题/关闭即托盘 → settings.json；全局配置 → config.json。
        var settings = new SettingsViewModel(
            bootstrapper.LogsDir,
            bootstrapper.Paths.Resolve("settings.json"),
            bootstrapper.Paths.Resolve("config.json"),
            readFile, writeFile,
            vm.AllItems, // 模块显隐（demo ModuleShowHide）：设置页开关直接驱动侧栏 ModuleItem。
            // 下载目录：展示"当前生效"的那个（可能来自 --downloads / FLYENV_DOWNLOADS / settings.json）。
            // 用 DownloadsDirPath 而不是 DownloadsDir：只看一眼设置页不该顺手建出目录。
            downloadsDirPath: bootstrapper.Paths.DownloadsDirPath);

        // 全局日志中心 VM（P8 界面 09）：聚合 {logs}/{module}/*.log。
        var logCenter = new GlobalLogViewModel(bootstrapper.LogsDir, bootstrapper.RegisteredModules);

        // 软件更新 VM（P8 界面 10）：检查/下载更新（后端能力未接入时显示「已是最新」占位）。
        var updates = new UpdateViewModel();

        // 关于 VM（P8 界面 11）：版本/模块统计（组合根注 IModuleRegistry）。
        var about = new AboutViewModel(bootstrapper.Registry);

        // 模块主视图扩展位（P8 界面 02 §4）：WebServer 分类 → 站点管理页签（A15 SiteCoordinator 数据面）。
        // 重要：ContentFactory 惰性创建控件——组合根阶段（StartWithClassicDesktopLifetime 之前）
        // new Avalonia 控件会提前触碰 Dispatcher.UIThread（Avalonia#17672），MainLoop 抛 PlatformNotSupportedException。
        var sites = new SiteManagementViewModel(bootstrapper.Sites, bootstrapper.PackageManager);

        // 启动组 VM（P8 设置扩充）：勾选生命周期模块 → 保存/一键启动（startup-groups.json 持久化）。
        var startupGroups = new StartupGroupViewModel(
            moduleRuntime, bootstrapper.Registry,
            bootstrapper.Paths.Resolve("startup-groups.json"), readFile, writeFile);

        // AI 助手 VM（demo AI 组件核心面）：Ollama 流式对话 → ai-chats.json。
        // 流式响应可能持续数分钟，HttpClient 超时设为无限（由停止按钮的 CancellationToken 控制）。
        var aiChat = new AiChatViewModel(
            bootstrapper.Paths.Resolve(AiChatDefaults.FileName),
            readFile, writeFile,
            new OllamaClient(new HttpClient { Timeout = Timeout.InfiniteTimeSpan }));

        // 定时任务（cron）：独立执行器把软超时放宽到 5 分钟（cron 常跑脚本）。
        // 轮询循环由调用方决定何时 Start（截图/测试宿主不启动，避免真跑命令）。
        var cronStorePath = bootstrapper.Paths.Resolve(CronService.FileName);
        var cron = new CronService(
            cronStorePath,
            Path.Combine(bootstrapper.LogsDir, "cron"),
            new CommandExecutionService(new CommandExecutionOptions { SoftTimeoutSeconds = 300 }),
            bootstrapper.BackgroundTasks);
        cron.Load();
        // 用 lambda 而不是方法组：组合根在 Avalonia 生命周期启动前执行，
        // 方法组会在此时就解析 Dispatcher.UIThread（可能绑到错误的线程）；
        // lambda 在事件真正触发时（应用已在跑）才解析。
        var cronVm = new CronViewModel(cron, cronStorePath, action => Avalonia.Threading.Dispatcher.UIThread.Post(action));

        var context = new ShellContext
        {
            Vm = vm,
            Shell = shell,
            PackageManager = bootstrapper.PackageManager,
            Platform = bootstrapper.Platform,
            ModuleRuntime = moduleRuntime,
            Events = bootstrapper.Events,
            Store = bootstrapper.Store,
            LogsDir = bootstrapper.LogsDir,
            DownloadsDir = bootstrapper.Paths.DownloadsDir,
            // 模块页要按"本地装没装"决定显示哪些页签（未装只留服务/包管理）。
            ModulesDir = bootstrapper.Paths.ModulesDir,
            Registry = bootstrapper.Registry,
            Diagnostics = diagnostics,
            Audit = audit,
            Settings = settings,
            LogCenter = logCenter,
            Updates = updates,
            About = about,
            StartupGroups = startupGroups,
            Sites = sites,
            SiteCoordinator = bootstrapper.Sites,
            CustomerModules = bootstrapper.CustomerModules,
            CustomerRuntime = bootstrapper.CustomerRuntime,
            AiChat = aiChat,
            Cron = cronVm,
            Terminal = bootstrapper.Terminal,
            Launch = launch,
        };

        return new DesktopShell(context with { PageRegistry = PageRegistrar.Build(context) }, cron);
    }
}
