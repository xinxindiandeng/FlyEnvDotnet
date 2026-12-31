using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Lifecycle.Preparers;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Notifications;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Privileges;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Sites;
using FlyEnv.Modules.Contributions;
using Serilog;

namespace FlyEnv.Cli;

/// <summary>
/// FlyEnv 命令行入口（开发文档 X6）。
/// 顶层分组 `pkg`（别名 `p`）：list/ls/l、fetch/f、install/i、remove/rm/r、source/src/s。
/// 经 PackageComposition 复用与桌面宿主同一套包装配（P12 复用优先）。
/// 所有命令名/别名/文案见 CliStrings（集中维护，避免散落硬编码）。
/// pkg 子命令实现见 <c>Program.Pkg.cs</c>。
/// </summary>
public static partial class Program
{
    // 别名表：规范名与别名均映射到规范名（大小写不敏感）。
    private static readonly IReadOnlyDictionary<string, string> GroupAliasMap = BuildAliasMap(CliStrings.GroupAliases);
    private static readonly IReadOnlyDictionary<string, string> SubAliasMap = BuildAliasMap(CliStrings.CommandAliases);

    /// <summary>进程入口（异步，返回退出码）。</summary>
    /// <param name="args">命令行参数。</param>
    /// <returns>0=成功；非 0=失败或用法错误。</returns>
    public static async Task<int> Main(string[] args)
    {
        // 输出被重定向时钉成 UTF-8。.NET 在"没有控制台"的进程里按 OEM 代码页（437）写 stdout，
        // 中文一律变成 '?'——实测 CI 日志里 "安装 mysql 26.10.0.1" 显示为 "?? mysql 26.10.0.1"，
        // 失败信息当场失去可读性。只在重定向时改：真实控制台上强制 UTF-8 会让 GBK 控制台变乱码。
        if (Console.IsOutputRedirected)
            Console.OutputEncoding = new UTF8Encoding(false);

        // 最先执行：切断标准句柄的继承性。否则 `flyenv service start nginx | grep …` 里
        // nginx 会继承本进程 stdout 的管道写端，CLI 退出后调用方仍收不到 EOF，整条管道永久挂起
        // （实测复现与根因见 StandardHandleHygiene 的注释）。
        StandardHandleHygiene.MakeStandardHandlesNonInheritable();

        // 决策：CLI 自管日志与后台任务登记（与桌面宿主对称，但更轻量）。
        var logger = LoggingBootstrapper.Configure();
        Log.Logger = logger;
        var registry = new BackgroundTaskRegistry();
        var events = new EventBus(logger, registry);

        var (runPath, downloads, commandArgs) = ParseArgs(args);
        var paths = new PathConfiguration(runPath, downloads);

        // paths 只读清单：不需要包/生命周期装配（也因此能在装配失败的环境里照样报目录）。
        if (commandArgs.Length > 0 && Resolve(GroupAliasMap, commandArgs[0]) == CliStrings.GroupPaths)
            return PathCommands.Run(paths);

        // 本地通知通道（安装完成/失败、服务暂停/恢复）：与桌面宿主同构。
        var notifier = new UserNotifier(paths, events, logger);

        using var composition = PackageComposition.Build(paths, events, notifier: notifier);

        // 生命周期协调装配（A3）：与桌面宿主同构（KeyedLock + 档案索引 + 执行器 + 环境贡献）。
        var executor = new CommandExecutionService();
        var keyedLock = new KeyedLock();
        var profiles = new PlatformProfileIndex(Path.Combine(AppContext.BaseDirectory, "Profiles"));
        await profiles.LoadAsync(CancellationToken.None).ConfigureAwait(false);
        // 环境注入注册表（I5）：灌入官方模块贡献表。
        var envContributions = new EnvironmentContributionRegistry();
        envContributions.Register(ModuleEnvironmentContributions.All);
        // 运行态存储（A11）：PID 文件持久化。
        var runtimeStore = new RuntimeStore(paths);
        // 端口特权探针（Linux rootless）：桌面宿主与 CLI 共用同一实现，判定无副作用。
        var portPrivileges = new LinuxPortPrivilegeProbe(executor);
        // 模块启动前置准备（对齐上游 FlyEnv）：nginx 注入 vhost include、php 生成 php.ini、
        // mysql 生成 my.ini 并首次初始化数据目录。未注册的模块行为不变。
        var vhostRoot = paths.Resolve("vhost");
        IServiceStartPreparer[] preparers =
        [
            new NginxStartPreparer(vhostRoot, logger),
            new ApacheStartPreparer(logger),
            new PhpStartPreparer(logger),
            new MysqlStartPreparer(executor, logger),
            new MariadbStartPreparer(executor, logger),
            new MongodbStartPreparer(logger),
            new EnsureDirectoryStartPreparer("rustfs", logger, "data"),
            // minio 的启动参数是 `server {root}/data`：目录不存在时它直接拒绝启动。
            // 与 rustfs 同一类问题（数据目录必须预先存在），所以用同一个准备器。
            new EnsureDirectoryStartPreparer("minio", logger, "data"),
            new ElasticsearchStartPreparer(logger),
            new TemporalStartPreparer(logger),
            new PostgresStartPreparer(executor, logger),
            new CaddyfileStartPreparer("caddy", logger),
            new CaddyfileStartPreparer("frankenphp", logger),
        ];
        var lifecycle = new LifecycleCoordinator(
            keyedLock, events, executor, composition.Store, profiles, envContributions, runtimeStore, composition.Platform, logger,
            paths.Resolve("shims"), livenessWindow: null, preparers: preparers,
            suspender: new ProcessSuspender(), notifier: notifier,
            // 端口特权门禁（Linux rootless）：80/443/53/21 这类声明端口在普通用户下绑不上，
            // 提前拦下并给出 setcap 命令，而不是让服务秒退。
            portPrivileges: portPrivileges);
        // A11 启动对账：恢复存活进程运行态，清理孤儿 PID 文件（含端口被抢告警）。
        await lifecycle.ReconcileAsync(CancellationToken.None).ConfigureAwait(false);

        // 站点协调器装配（A15）：hosts（真实系统文件）+ 证书 + 网关 + 审计 + vhost 根。
        var siteStore = new SiteStore(paths.Resolve("sites.json"));
        var gateway = new WebServerGateway(keyedLock, executor, lifecycle, profiles, composition.Platform, logger);
        var sites = new SiteCoordinator(
            keyedLock, events, siteStore,
            new HostsFileService(), new CertificateService(), gateway,
            new AuditStore(Path.Combine(paths.LogsDir, AuditStore.DefaultFileName)), paths.Resolve("vhost"), logger);
        // 隧道协调器（A15 / P4 结转）：cloudflared 托管（tunnel:{site} 单飞）。
        var tunnels = new TunnelCoordinator(keyedLock, executor, siteStore, logger);

        try
        {
            return await RunAsync(commandArgs, composition, lifecycle, sites, tunnels,
                profiles, portPrivileges, paths, logger, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // 决策：CLI 不订阅事件，无后台循环；仅统一取消并释放 HttpClient。
            await registry.CancelAllAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 解析全局选项并剥离，返回运行目录、下载目录与纯命令令牌。
    /// 全局选项（-r/--runpath、--downloads）可出现在任意位置，剥离后不影响命令解析。
    /// </summary>
    /// <param name="args">原始参数。</param>
    /// <returns>（运行目录覆盖，下载目录覆盖，命令令牌）。</returns>
    private static (string? RunPath, string? Downloads, string[] CommandArgs) ParseArgs(string[] args)
    {
        string? runPath = null;
        string? downloads = null;
        var tokens = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == CliStrings.OptRunPath || args[i] == CliStrings.OptRunPathShort)
            {
                if (i + 1 < args.Length)
                    runPath = args[++i];
            }
            else if (args[i] == CliStrings.OptDownloads)
            {
                if (i + 1 < args.Length)
                    downloads = args[++i];
            }
            else
            {
                tokens.Add(args[i]);
            }
        }
        return (runPath, downloads, tokens.ToArray());
    }

    /// <summary>按别名解析后的规范子命令分派。</summary>
    private static async Task<int> RunAsync(string[] args, PackageComposition composition,
        ILifecycleCoordinator lifecycle, SiteCoordinator sites, TunnelCoordinator tunnels,
        PlatformProfileIndex profiles, LinuxPortPrivilegeProbe portPrivileges,
        IPathConfiguration paths, ILogger logger, CancellationToken ct)
    {
        // 至少需顶层分组；缺省或非法打印用法。
        if (args.Length < 1)
        {
            PrintUsage();
            return 1;
        }

        var group = Resolve(GroupAliasMap, args[0]);
        if (group == CliStrings.GroupPkg)
            return await RunPkgAsync(args, composition, lifecycle, ct).ConfigureAwait(false);
        if (group == CliStrings.GroupSvc)
            return await RunSvcAsync(args, lifecycle, ct).ConfigureAwait(false);
        if (group == CliStrings.GroupSite)
            return await RunSiteAsync(args, sites, tunnels, ct).ConfigureAwait(false);
        if (group == CliStrings.GroupPrivilege)
            return await RunPrivilegeAsync(args, composition, profiles, portPrivileges, ct).ConfigureAwait(false);
        if (group == CliStrings.GroupStore)
            return await RunStoreAsync(args, composition, profiles, lifecycle, paths, logger, ct).ConfigureAwait(false);

        PrintUsage();
        return 1;
    }

    /// <summary>privilege 分组分派（Linux 特权端口判定与一次性授权；处理器见 PrivilegeCommands）。</summary>
    private static async Task<int> RunPrivilegeAsync(string[] args, PackageComposition composition,
        PlatformProfileIndex profiles, LinuxPortPrivilegeProbe portPrivileges, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine(CliStrings.MsgPrivilegeStatusUsage);
            return 1;
        }

        var sub = Resolve(SubAliasMap, args[1]);
        var rest = args.Skip(2).ToArray();
        return sub switch
        {
            CliStrings.CmdStatus => await PrivilegeCommands.StatusAsync(
                profiles, composition.Platform, portPrivileges, composition.Store, rest, ct).ConfigureAwait(false),
            CliStrings.CmdGrant => await PrivilegeCommands.GrantAsync(
                profiles, composition.Platform, portPrivileges, composition.Store, rest, ct).ConfigureAwait(false),
            CliStrings.CmdRevoke => await PrivilegeCommands.RevokeAsync(
                profiles, composition.Platform, portPrivileges, composition.Store, rest, ct).ConfigureAwait(false),
            _ => InvalidSubcommand(sub),
        };
    }

    /// <summary>store 分组分派（商店全量遍历；处理器见 SweepCommands）。</summary>
    private static async Task<int> RunStoreAsync(string[] args, PackageComposition composition,
        PlatformProfileIndex profiles, ILifecycleCoordinator lifecycle, IPathConfiguration paths,
        ILogger logger, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine(CliStrings.MsgSweepUsage);
            return 1;
        }

        var sub = Resolve(SubAliasMap, args[1]);
        var rest = args.Skip(2).ToArray();
        return sub switch
        {
            CliStrings.CmdSweep => await SweepCommands.SweepAsync(
                composition, profiles, lifecycle, paths, logger, rest, ct).ConfigureAwait(false),
            _ => InvalidSubcommand(sub),
        };
    }

    /// <summary>pkg 分组分派。</summary>
    /// <remarks>
    /// 需要 <paramref name="lifecycle"/> 只为一件事：卸载前判"这个版本是否正在跑"。
    /// 否则 <c>pkg remove</c> 会对着运行中的服务删文件（Windows 报"被占用"，
    /// Linux 静默成功并留下"文件没了、进程还在"的假状态）。
    /// </remarks>
    private static async Task<int> RunPkgAsync(string[] args, PackageComposition composition,
        ILifecycleCoordinator lifecycle, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            PrintUsage();
            return 1;
        }

        var sub = Resolve(SubAliasMap, args[1]);
        var rest = args.Skip(2).ToArray();
        return sub switch
        {
            CliStrings.CmdList => await PkgListAsync(composition, ct).ConfigureAwait(false),
            CliStrings.CmdFetch => await PkgFetchAsync(composition, rest, ct).ConfigureAwait(false),
            CliStrings.CmdInstall => await PkgInstallAsync(composition, rest, ct).ConfigureAwait(false),
            CliStrings.CmdRemove => await PkgRemoveAsync(composition, lifecycle, rest, ct).ConfigureAwait(false),
            CliStrings.CmdSource => await PkgSourceAsync(composition, ct).ConfigureAwait(false),
            CliStrings.CmdReconcile => await PkgReconcileAsync(composition, ct).ConfigureAwait(false),
            _ => InvalidSubcommand(sub),
        };
    }

    /// <summary>service 分组分派（A3 生命周期仲裁入口；处理器见 ServiceCommands）。</summary>
    private static async Task<int> RunSvcAsync(string[] args, ILifecycleCoordinator lifecycle, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            PrintUsage();
            return 1;
        }

        var sub = Resolve(SubAliasMap, args[1]);
        var rest = args.Skip(2).ToArray();
        return sub switch
        {
            CliStrings.CmdStart => await ServiceCommands.StartAsync(lifecycle, rest, ct).ConfigureAwait(false),
            CliStrings.CmdStop => await ServiceCommands.StopAsync(lifecycle, rest, ct).ConfigureAwait(false),
            CliStrings.CmdPause => await ServiceCommands.PauseAsync(lifecycle, rest, ct).ConfigureAwait(false),
            CliStrings.CmdResume => await ServiceCommands.ResumeAsync(lifecycle, rest, ct).ConfigureAwait(false),
            CliStrings.CmdStatus => ServiceCommands.Status(lifecycle, rest),
            CliStrings.CmdSwitch => await ServiceCommands.SwitchAsync(lifecycle, rest, ct).ConfigureAwait(false),
            _ => InvalidSubcommand(sub),
        };
    }

    /// <summary>site 分组分派（A15 站点全流程 + P4 隧道；处理器见 SiteCommands）。</summary>
    private static async Task<int> RunSiteAsync(string[] args, SiteCoordinator sites, TunnelCoordinator tunnels, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            PrintUsage();
            return 1;
        }

        var sub = Resolve(SubAliasMap, args[1]);
        var rest = args.Skip(2).ToArray();
        return sub switch
        {
            CliStrings.CmdCreate => await SiteCommands.CreateAsync(sites, rest, ct).ConfigureAwait(false),
            CliStrings.CmdUpdate => await SiteCommands.UpdateAsync(sites, rest, ct).ConfigureAwait(false),
            CliStrings.CmdDelete => await SiteCommands.DeleteAsync(sites, rest, ct).ConfigureAwait(false),
            CliStrings.CmdList => SiteCommands.List(sites),
            CliStrings.CmdTunnel => await SiteCommands.TunnelAsync(tunnels, rest, ct).ConfigureAwait(false),
            CliStrings.CmdTunnelStop => await SiteCommands.TunnelStopAsync(tunnels, rest, ct).ConfigureAwait(false),
            _ => InvalidSubcommand(sub),
        };
    }

    /// <summary>非法子命令处理。</summary>
    private static int InvalidSubcommand(string sub)
    {
        Console.Error.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgUnknownSub, sub));
        PrintUsage();
        return 1;
    }

    /// <summary>打印用法说明（标题 + 动态用法行）。</summary>
    private static void PrintUsage()
    {
        Console.WriteLine(CliStrings.UsageTitle);
        foreach (var line in CliStrings.UsageLines())
            Console.WriteLine(line);
    }

    /// <summary>将输入令牌经别名表解析为规范名（大小写不敏感）；未命中返回原值。</summary>
    private static string Resolve(IReadOnlyDictionary<string, string> map, string token)
        => map.TryGetValue(token, out var canonical) ? canonical : token;

    /// <summary>由「规范名→别名列表」构建「任意令牌→规范名」扁平表（含规范名自身）。</summary>
    private static IReadOnlyDictionary<string, string> BuildAliasMap(IReadOnlyDictionary<string, IReadOnlyList<string>> defs)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (canonical, aliases) in defs)
        {
            map[canonical] = canonical;
            foreach (var alias in aliases)
                map[alias] = canonical;
        }
        return map;
    }
}
