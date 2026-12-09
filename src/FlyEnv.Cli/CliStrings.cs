using FlyEnv.Core.Localization;

namespace FlyEnv.Cli;

/// <summary>
/// CLI 文本与命令字典（集中维护，避免散落硬编码，编程规范：单一事实源/可维护）。
/// 命令名/选项/别名表为协议与结构值（保持 const，供 switch case 标签与解析表使用）；
/// 提示文案为本地化文本（经 Core StringCatalog 取用，i18n 就绪：新增语言仅需追加 Register）。
/// </summary>
internal static class CliStrings
{
    static CliStrings()
    {
        StringCatalog.Register("cli.usage.title", "FlyEnv 命令行用法：");
        StringCatalog.Register("cli.msg.noPackages", "（无已登记包）");
        StringCatalog.Register("cli.msg.listHeader", "已登记包（{0}）：");
        StringCatalog.Register("cli.msg.registeredSources", "已注册源（{0}）：");
        StringCatalog.Register("cli.msg.fetchHeader", "模块 {0} 在线版本（{1}）：");
        StringCatalog.Register("cli.msg.installing", "安装 {0} {1} ...");
        StringCatalog.Register("cli.msg.installDone", "安装完成，解压目录：{0}");
        StringCatalog.Register("cli.msg.removed", "已卸载 {0}（解压目录已删除；下载缓存保留，重装不必再下一遍）。");
        // 卸载失败时把错误码也打出来：CLI 没有悬停详情，正文与码只能同屏给。
        StringCatalog.Register("cli.msg.removeFailed", "卸载失败（{0}）：{1}");
        // 运行中的版本不能删——这是一句"可执行的下一步"，所以给完整指引而不是错误码。
        StringCatalog.Register("cli.msg.removeRunning", "{0} {1} 正在运行：请先执行 flyenv service stop {0} 再卸载。");
        StringCatalog.Register("cli.msg.fetchUsage", "用法：flyenv pkg fetch <module>");
        StringCatalog.Register("cli.msg.installUsage", "用法：flyenv pkg install <module> <version>");
        StringCatalog.Register("cli.msg.removeUsage", "用法：flyenv pkg remove <module> <version>");
        StringCatalog.Register("cli.msg.versionNotFound", "未找到模块 {0} 的版本 {1}（远端可能无该版本）。");
        StringCatalog.Register("cli.msg.installFailed", "安装失败：{0}");
        StringCatalog.Register("cli.msg.unknownSub", "未知子命令：{0}");
        StringCatalog.Register("cli.msg.sourceFormat", "  {0,-20} 类型={1}");
        StringCatalog.Register("cli.msg.listFormat", "  {0,-28} [{1}]  {2}");
        StringCatalog.Register("cli.msg.fetchFormat", "  {0,-12} 源={1,-16} {2}");
        StringCatalog.Register("cli.msg.progressPercent", "\r  下载 {0}%");
        // 输出被重定向（CI/管道）时用这一条：按体积分档打一行，不带 \r。
        StringCatalog.Register("cli.msg.progressStep", "  下载中：{0} MB");
        StringCatalog.Register("cli.msg.progressError", "  下载错误：{0}");
        StringCatalog.Register("cli.msg.progressDone", "  完成：{0}/{1} 字节");
        StringCatalog.Register("cli.msg.reconcileDone", "对账完成：补登 {0}，移除 {1}");
        StringCatalog.Register("cli.msg.reconcileNoop", "对账完成：无差异");
        // service 分组（A3 生命周期）
        StringCatalog.Register("cli.msg.serviceStartUsage", "用法：flyenv service start <module> <version>");
        StringCatalog.Register("cli.msg.serviceStopUsage", "用法：flyenv service stop <module>");
        StringCatalog.Register("cli.msg.serviceStarted", "{0} {1} 已启动（pid={2}）");
        StringCatalog.Register("cli.msg.serviceStopped", "{0} 已停止");
        StringCatalog.Register("cli.msg.servicePauseUsage", "用法：flyenv service pause <module>");
        StringCatalog.Register("cli.msg.servicePaused", "{0} 已暂停（pid={1}，端口未释放；用 resume 恢复）");
        StringCatalog.Register("cli.msg.serviceResumed", "{0} 已恢复（pid={1}）");
        StringCatalog.Register("cli.msg.serviceRunning", "{0} 运行中（版本 {1}，pid={2}）");
        StringCatalog.Register("cli.msg.serviceNotRunning", "{0} 未运行");
        StringCatalog.Register("cli.msg.serviceFailed", "{0}：{1}");
        StringCatalog.Register("cli.msg.serviceSwitchUsage", "用法：flyenv service switch <module> <version>");
        StringCatalog.Register("cli.msg.serviceSwitched", "{0} 已切换到 {1}（pid={2}）");
        // site 分组（A15 站点全流程）
        StringCatalog.Register("cli.msg.siteCreateUsage", "用法：flyenv site create <domain> [--root dir] [--port n] [--php 版本] [--ssl] [--alias a1,a2] [--skip-hosts]");
        StringCatalog.Register("cli.msg.siteDeleteUsage", "用法：flyenv site delete <domain>");
        // 不写「hosts 已写入」：--skip-hosts 时不写，笼统承诺会变成假消息。
        // 也不写 "reload"：改站点配置走的是整重启（reload 在 Windows 版 nginx 上不可信，FLY1605）。
        StringCatalog.Register("cli.msg.siteCreated", "站点 {0} 已创建（根目录 {1}，端口 {2}）");
        StringCatalog.Register("cli.msg.siteUpdateUsage", "用法：flyenv site update <domain> [--name 新域名] [--port n] [--root dir] [--type static|php|node] [--php 版本] [--alias a1,a2] [--skip-hosts]");
        StringCatalog.Register("cli.msg.siteUpdated", "站点 {0} 已更新（端口 {1}）");
        StringCatalog.Register("cli.msg.siteBadPort", "站点域名里的端口无效（应为 1–65535）：{0}");
        // 不写「旧 conf/hosts/证书已清理」：--skip-hosts 时 hosts 行没删，笼统承诺会变成假消息。
        StringCatalog.Register("cli.msg.siteRenamed", "站点 {0} 已改名为 {1}（端口 {2}）");
        StringCatalog.Register("cli.msg.siteDeleted", "站点 {0} 已删除（hosts/conf 已还原）");
        StringCatalog.Register("cli.msg.siteFailed", "站点 {0}：{1}");
        StringCatalog.Register("cli.msg.siteListFormat", "  {0,-24} :{1,-6} {2}");
        StringCatalog.Register("cli.msg.tunnelUsage", "用法：flyenv site tunnel <domain> | flyenv site tunnel-stop <domain>");
        StringCatalog.Register("cli.msg.tunnelStarted", "站点 {0} 隧道已启动（cloudflared 托管）");
        StringCatalog.Register("cli.msg.tunnelStopped", "站点 {0} 隧道已停止");
        // paths 分组（目录清单：只读；把"哪里会写盘、哪些可以清"摆到用户面前）
        StringCatalog.Register("cli.msg.pathsRunpath", "运行目录：{0}");
        StringCatalog.Register("cli.msg.pathsDownloads", "下载目录：{0}（{1}）");
        StringCatalog.Register("cli.msg.pathsOriginDefault", "默认：运行目录下的 downloads");
        StringCatalog.Register("cli.msg.pathsOriginSettings", "来自 settings.json 的 downloadsDir");
        StringCatalog.Register("cli.msg.pathsOriginEnvironment", "来自环境变量 FLYENV_DOWNLOADS");
        StringCatalog.Register("cli.msg.pathsOriginCommandLine", "来自命令行 --downloads");
        StringCatalog.Register("cli.msg.pathsHeader", "  {0,-22} {1,-8} {2,7} {3,11}  {4}");
        StringCatalog.Register("cli.msg.pathsRow", "  {0,-22} {1,-8} {2,7} {3,11}  {4}");
        StringCatalog.Register("cli.msg.pathsPresent", "存在");
        StringCatalog.Register("cli.msg.pathsAbsent", "不存在");
        StringCatalog.Register("cli.msg.pathsPartLeft", "下载残片（.part）{0} 个：可安全删除（中断下载留下的）");
        StringCatalog.Register("cli.msg.pathsNonAscii", "警告：运行目录含非 ASCII 字符，MySQL 在该目录下无法启动（规范 FLY1601），建议换纯英文目录");
        StringCatalog.Register("cli.msg.pathsHint", "只读命令：不删除任何文件。要清理请按最后一列判断后手动删除子目录（清完可重装/重新下载）。");
        // privilege 分组（Linux rootless：特权端口判定与一次性授权）
        StringCatalog.Register("cli.msg.privilegeHeader", "需要特权端口的模块（判定依据：ip_unprivileged_port_start / 文件能力 / 是否真实 root）：");
        StringCatalog.Register("cli.msg.privilegeRow", "  {0,-14} 端口 {1,-12} {2,-12} {3}");
        StringCatalog.Register("cli.msg.privilegeSuggest", "      授权命令：{0}");
        StringCatalog.Register("cli.msg.privilegeNone", "  （没有模块声明特权端口）");
        StringCatalog.Register("cli.msg.privilegeBlocked", "共 {0} 个模块缺少绑定能力——按上面的命令授权一次即可（升级覆盖二进制后需重新授权）。");
        StringCatalog.Register("cli.msg.privilegeStatusUsage", "用法：flyenv privilege status [module]");
        StringCatalog.Register("cli.msg.privilegeGrantUsage", "用法：flyenv privilege grant <module>（需 root；否则会给出 sudo 命令）");
        StringCatalog.Register("cli.msg.privilegeRevokeUsage", "用法：flyenv privilege revoke <module>（需 root）");
        StringCatalog.Register("cli.msg.privilegeNoSection", "模块 {0} 在当前平台没有档案节，无法定位可执行文件");
        StringCatalog.Register("cli.msg.privilegeNoInstall", "模块 {0} 尚未安装，请先 flyenv pkg install 再授权（授权作用于具体文件）");
        StringCatalog.Register("cli.msg.privilegeFailed", "授权失败：{0}");
        StringCatalog.Register("cli.msg.privilegeAfter", "复判结果：{0}（{1}）");
        StringCatalog.Register("cli.msg.privilegeStateNotRequired", "无需特权");
        StringCatalog.Register("cli.msg.privilegeStatePermitted", "已可绑定");
        StringCatalog.Register("cli.msg.privilegeStateNeedsGrant", "缺少能力");
        StringCatalog.Register("cli.msg.privilegeStateUnsupported", "不判定");
        // store 分组（商店全量遍历：下载 → 安装 → 启动 → 探活 → 停止 → 清理）
        StringCatalog.Register("cli.msg.sweepUsage",
            "用法：flyenv store sweep [module...] [--small N] [--large-mb N] [--disk-mb N] [--liveness N] [--keep] [--only-small|--only-large] [--dry-run] [--json <path>]");
        StringCatalog.Register("cli.msg.sweepDiscover", "遍历商店服务：发现 {0} 个模块，正在查询在线版本与包体积 ...");
        StringCatalog.Register("cli.msg.sweepPlan", "计划：{0} 个目标 → {1} 批（小批并发 {2}，大服务阈值 {3} MB）");
        StringCatalog.Register("cli.msg.sweepPlanRow", "  {0,-16} {1,-12} {2,-10} {3}");
        StringCatalog.Register("cli.msg.sweepResultRow", "{0} {1,-16} {2,-12} {3,-14} {4,7} ms  {5}");
        StringCatalog.Register("cli.msg.sweepSummary", "遍历完成：通过 {0}/{1}，缺陷 {2}，未覆盖 {3}");
        StringCatalog.Register("cli.msg.sweepSummaryGroup", "  {0}（{1}）：{2}");
        StringCatalog.Register("cli.msg.sweepJson", "JSONL 报告：{0}");
        StringCatalog.Register("cli.msg.sweepCanceled", "遍历已取消（已完成的结论仍可在日志中查看）");
        StringCatalog.Register("cli.msg.sweepUnknownOption", "未知选项：{0}");
    }

    /// <summary>顶层命令分组名。</summary>
    public const string GroupPkg = "pkg";
    /// <summary>service 分组（A3 生命周期仲裁）。</summary>
    public const string GroupSvc = "service";
    /// <summary>site 分组（A15 站点全流程）。</summary>
    public const string GroupSite = "site";
    /// <summary>paths 分组（目录清单：只读，不删任何文件）。</summary>
    public const string GroupPaths = "paths";
    /// <summary>privilege 分组（Linux 特权端口判定与一次性授权）。</summary>
    public const string GroupPrivilege = "privilege";
    /// <summary>store 分组（商店全量遍历）。</summary>
    public const string GroupStore = "store";

    /// <summary>分组别名（规范名 → 别名集合）。</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> GroupAliases = new Dictionary<string, IReadOnlyList<string>>
    {
        [GroupPkg] = ["p"],
        [GroupSvc] = ["svc"],
        [GroupSite] = [], // 不设短别名：s 与 pkg source 子命令别名冲突
        [GroupPaths] = ["dirs", "dir"],
        [GroupPrivilege] = ["priv", "cap"],
        [GroupStore] = ["shop"],
    };

    /// <summary>子命令规范名。</summary>
    public const string CmdList = "list";
    public const string CmdFetch = "fetch";
    public const string CmdInstall = "install";
    public const string CmdRemove = "remove";
    public const string CmdSource = "source";
    public const string CmdReconcile = "reconcile";
    /// <summary>service 子命令。</summary>
    public const string CmdStart = "start";
    public const string CmdStop = "stop";
    public const string CmdPause = "pause";
    public const string CmdResume = "resume";
    public const string CmdStatus = "status";
    public const string CmdSwitch = "switch";
    /// <summary>site 子命令。</summary>
    public const string CmdCreate = "create";
    public const string CmdDelete = "delete";
    /// <summary>site 子命令：修改（改端口/域名/根目录/PHP 版本）。</summary>
    public const string CmdUpdate = "update";
    /// <summary>site 子命令：启动隧道（P4 结转）。</summary>
    public const string CmdTunnel = "tunnel";
    /// <summary>site 子命令：停止隧道。</summary>
    public const string CmdTunnelStop = "tunnel-stop";
    /// <summary>privilege 子命令：授予文件能力。</summary>
    public const string CmdGrant = "grant";
    /// <summary>privilege 子命令：撤销文件能力。</summary>
    public const string CmdRevoke = "revoke";
    /// <summary>store 子命令：全量遍历（下载→安装→启动→探活→停止→清理）。</summary>
    public const string CmdSweep = "sweep";

    /// <summary>子命令别名表（规范名 → 别名集合）。</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> CommandAliases = new Dictionary<string, IReadOnlyList<string>>
    {
        [CmdList] = ["ls", "l"],
        [CmdFetch] = ["f"],
        [CmdInstall] = ["i"],
        [CmdRemove] = ["rm", "r"],
        [CmdSource] = ["src", "s"],
        [CmdReconcile] = ["rc"],
        [CmdStart] = [],
        [CmdStop] = [],
        [CmdPause] = ["ps"],
        [CmdResume] = ["rs"],
        [CmdStatus] = ["st"],
        [CmdSwitch] = ["sw"],
        [CmdCreate] = ["mk"],
        [CmdDelete] = ["del"],
        [CmdUpdate] = ["up"],
        [CmdTunnel] = ["tn"],
        [CmdTunnelStop] = ["tn-stop"],
        [CmdGrant] = ["gr"],
        [CmdRevoke] = ["rv"],
        [CmdSweep] = [],
    };

    /// <summary>运行目录选项（长/短）。</summary>
    public const string OptRunPath = "--runpath";
    public const string OptRunPathShort = "-r";

    /// <summary>下载目录选项（与 FLYENV_DOWNLOADS / settings.json 等价）。</summary>
    public const string OptDownloads = "--downloads";

    /// <summary>用法标题。</summary>
    public static string UsageTitle => StringCatalog.Get("cli.usage.title");

    /// <summary>构建用法行（引用命令常量，避免重复硬编码）。</summary>
    /// <returns>用法行列表。</returns>
    public static IReadOnlyList<string> UsageLines() => new[]
    {
        $"  flyenv {GroupPkg} {CmdList}                      列出已登记包",
        $"  flyenv {GroupPkg} {CmdFetch} <module>            查询在线版本",
        $"  flyenv {GroupPkg} {CmdInstall} <module> <ver>    下载并安装",
        $"  flyenv {GroupPkg} {CmdRemove} <module> <ver>     卸载（删解压目录 + 清索引）",
        $"  flyenv {GroupPkg} {CmdSource}                    列出已注册源",
        $"  flyenv {GroupPkg} {CmdReconcile}                 对账 modules 目录与索引",
        $"  flyenv {GroupSvc} {CmdStart} <module> <ver>      启动服务",
        $"  flyenv {GroupSvc} {CmdStop} <module>             停止服务",
        $"  flyenv {GroupSvc} {CmdPause} <module>            暂停服务（挂起进程，端口仍占用）",
        $"  flyenv {GroupSvc} {CmdResume} <module>           恢复服务（从挂起点继续）",
        $"  flyenv {GroupSvc} {CmdStatus} [<module>]         查询服务状态",
        $"  flyenv {GroupSvc} {CmdSwitch} <module> <ver>     切换运行版本",
        $"  flyenv {GroupSite} {CmdCreate} <domain> --root <dir> [--port n] [--php v] [--ssl] [--tunnel] [--alias a1,a2] [--skip-hosts]  创建站点",
        $"  flyenv {GroupSite} {CmdUpdate} <domain> [--name 新域名] [--port n] [--root <dir>] [--type t] [--php v]  修改站点",
        $"  flyenv {GroupSite} {CmdDelete} <domain>          删除站点（hosts/conf 还原）",
        $"  flyenv {GroupSite} {CmdList}                     列出全部站点",
        $"  flyenv {GroupSite} {CmdTunnel} <domain>          启动 Cloudflare Tunnel",
        $"  flyenv {GroupSite} {CmdTunnelStop} <domain>      停止站点隧道",
        $"  flyenv {GroupPaths}                             列出运行目录与各子目录（占用/可否清理）",
        $"  flyenv {GroupPrivilege} {CmdStatus} [<module>]        检查特权端口绑定能力（Linux rootless）",
        $"  flyenv {GroupPrivilege} {CmdGrant} <module>            授予 cap_net_bind_service（需 root）",
        $"  flyenv {GroupPrivilege} {CmdRevoke} <module>           撤销 cap_net_bind_service（需 root）",
        $"  flyenv {GroupStore} {CmdSweep} [module...]         遍历商店服务：下载→安装→启动→探活→停止→清理",
        $"可选全局参数：{OptRunPathShort} <dir> / {OptRunPath} <dir> 覆盖运行目录；{OptDownloads} <dir> 指定下载目录",
    };

    /// <summary>提示文案（{n} 为 string.Format 占位符）。</summary>
    public static string MsgNoPackages => StringCatalog.Get("cli.msg.noPackages");
    public static string MsgListHeader => StringCatalog.Get("cli.msg.listHeader");
    public static string MsgRegisteredSources => StringCatalog.Get("cli.msg.registeredSources");
    public static string MsgFetchHeader => StringCatalog.Get("cli.msg.fetchHeader");
    public static string MsgInstalling => StringCatalog.Get("cli.msg.installing");
    public static string MsgInstallDone => StringCatalog.Get("cli.msg.installDone");
    public static string MsgRemoved => StringCatalog.Get("cli.msg.removed");
    public static string MsgRemoveFailed => StringCatalog.Get("cli.msg.removeFailed");
    public static string MsgRemoveRunning => StringCatalog.Get("cli.msg.removeRunning");
    public static string MsgFetchUsage => StringCatalog.Get("cli.msg.fetchUsage");
    public static string MsgInstallUsage => StringCatalog.Get("cli.msg.installUsage");
    public static string MsgRemoveUsage => StringCatalog.Get("cli.msg.removeUsage");
    public static string MsgVersionNotFound => StringCatalog.Get("cli.msg.versionNotFound");
    public static string MsgInstallFailed => StringCatalog.Get("cli.msg.installFailed");
    public static string MsgUnknownSub => StringCatalog.Get("cli.msg.unknownSub");
    public static string MsgSourceFormat => StringCatalog.Get("cli.msg.sourceFormat");
    public static string MsgListFormat => StringCatalog.Get("cli.msg.listFormat");
    public static string MsgFetchFormat => StringCatalog.Get("cli.msg.fetchFormat");

    /// <summary>进度提示（供 ConsoleProgress 使用）。</summary>
    public static string MsgProgressPercent => StringCatalog.Get("cli.msg.progressPercent");
    public static string MsgProgressStep => StringCatalog.Get("cli.msg.progressStep");
    public static string MsgProgressError => StringCatalog.Get("cli.msg.progressError");
    public static string MsgProgressDone => StringCatalog.Get("cli.msg.progressDone");
    public static string MsgReconcileDone => StringCatalog.Get("cli.msg.reconcileDone");
    public static string MsgReconcileNoop => StringCatalog.Get("cli.msg.reconcileNoop");

    /// <summary>service 分组文案。</summary>
    public static string MsgServiceStartUsage => StringCatalog.Get("cli.msg.serviceStartUsage");
    public static string MsgServiceStopUsage => StringCatalog.Get("cli.msg.serviceStopUsage");
    public static string MsgServiceStarted => StringCatalog.Get("cli.msg.serviceStarted");
    public static string MsgServiceStopped => StringCatalog.Get("cli.msg.serviceStopped");
    public static string MsgServicePauseUsage => StringCatalog.Get("cli.msg.servicePauseUsage");
    public static string MsgServicePaused => StringCatalog.Get("cli.msg.servicePaused");
    public static string MsgServiceResumed => StringCatalog.Get("cli.msg.serviceResumed");
    public static string MsgServiceRunning => StringCatalog.Get("cli.msg.serviceRunning");
    public static string MsgServiceNotRunning => StringCatalog.Get("cli.msg.serviceNotRunning");
    public static string MsgServiceFailed => StringCatalog.Get("cli.msg.serviceFailed");
    public static string MsgServiceSwitchUsage => StringCatalog.Get("cli.msg.serviceSwitchUsage");
    public static string MsgServiceSwitched => StringCatalog.Get("cli.msg.serviceSwitched");

    /// <summary>site 分组文案。</summary>
    public static string MsgSiteCreateUsage => StringCatalog.Get("cli.msg.siteCreateUsage");
    public static string MsgSiteDeleteUsage => StringCatalog.Get("cli.msg.siteDeleteUsage");
    public static string MsgSiteCreated => StringCatalog.Get("cli.msg.siteCreated");
    public static string MsgSiteUpdateUsage => StringCatalog.Get("cli.msg.siteUpdateUsage");
    public static string MsgSiteUpdated => StringCatalog.Get("cli.msg.siteUpdated");
    public static string MsgSiteRenamed => StringCatalog.Get("cli.msg.siteRenamed");
    public static string MsgSiteDeleted => StringCatalog.Get("cli.msg.siteDeleted");
    public static string MsgSiteFailed => StringCatalog.Get("cli.msg.siteFailed");
    public static string MsgSiteBadPort => StringCatalog.Get("cli.msg.siteBadPort");
    public static string MsgSiteListFormat => StringCatalog.Get("cli.msg.siteListFormat");
    public static string MsgTunnelUsage => StringCatalog.Get("cli.msg.tunnelUsage");
    public static string MsgTunnelStarted => StringCatalog.Get("cli.msg.tunnelStarted");
    public static string MsgTunnelStopped => StringCatalog.Get("cli.msg.tunnelStopped");

    /// <summary>paths 分组文案。</summary>
    public static string MsgPathsRunpath => StringCatalog.Get("cli.msg.pathsRunpath");
    public static string MsgPathsDownloads => StringCatalog.Get("cli.msg.pathsDownloads");
    public static string MsgPathsOriginDefault => StringCatalog.Get("cli.msg.pathsOriginDefault");
    public static string MsgPathsOriginSettings => StringCatalog.Get("cli.msg.pathsOriginSettings");
    public static string MsgPathsOriginEnvironment => StringCatalog.Get("cli.msg.pathsOriginEnvironment");
    public static string MsgPathsOriginCommandLine => StringCatalog.Get("cli.msg.pathsOriginCommandLine");
    public static string MsgPathsHeader => StringCatalog.Get("cli.msg.pathsHeader");
    public static string MsgPathsRow => StringCatalog.Get("cli.msg.pathsRow");
    public static string MsgPathsPresent => StringCatalog.Get("cli.msg.pathsPresent");
    public static string MsgPathsAbsent => StringCatalog.Get("cli.msg.pathsAbsent");
    public static string MsgPathsPartLeft => StringCatalog.Get("cli.msg.pathsPartLeft");
    public static string MsgPathsNonAscii => StringCatalog.Get("cli.msg.pathsNonAscii");
    public static string MsgPathsHint => StringCatalog.Get("cli.msg.pathsHint");

    /// <summary>privilege 分组文案。</summary>
    public static string MsgPrivilegeHeader => StringCatalog.Get("cli.msg.privilegeHeader");
    public static string MsgPrivilegeRow => StringCatalog.Get("cli.msg.privilegeRow");
    public static string MsgPrivilegeSuggest => StringCatalog.Get("cli.msg.privilegeSuggest");
    public static string MsgPrivilegeNone => StringCatalog.Get("cli.msg.privilegeNone");
    public static string MsgPrivilegeBlocked => StringCatalog.Get("cli.msg.privilegeBlocked");
    public static string MsgPrivilegeStatusUsage => StringCatalog.Get("cli.msg.privilegeStatusUsage");
    public static string MsgPrivilegeGrantUsage => StringCatalog.Get("cli.msg.privilegeGrantUsage");
    public static string MsgPrivilegeRevokeUsage => StringCatalog.Get("cli.msg.privilegeRevokeUsage");
    public static string MsgPrivilegeNoSection => StringCatalog.Get("cli.msg.privilegeNoSection");
    public static string MsgPrivilegeNoInstall => StringCatalog.Get("cli.msg.privilegeNoInstall");
    public static string MsgPrivilegeFailed => StringCatalog.Get("cli.msg.privilegeFailed");
    public static string MsgPrivilegeAfter => StringCatalog.Get("cli.msg.privilegeAfter");
    public static string MsgPrivilegeStateNotRequired => StringCatalog.Get("cli.msg.privilegeStateNotRequired");
    public static string MsgPrivilegeStatePermitted => StringCatalog.Get("cli.msg.privilegeStatePermitted");
    public static string MsgPrivilegeStateNeedsGrant => StringCatalog.Get("cli.msg.privilegeStateNeedsGrant");
    public static string MsgPrivilegeStateUnsupported => StringCatalog.Get("cli.msg.privilegeStateUnsupported");

    /// <summary>store 分组文案（全量遍历）。</summary>
    public static string MsgSweepUsage => StringCatalog.Get("cli.msg.sweepUsage");
    public static string MsgSweepDiscover => StringCatalog.Get("cli.msg.sweepDiscover");
    public static string MsgSweepPlan => StringCatalog.Get("cli.msg.sweepPlan");
    public static string MsgSweepPlanRow => StringCatalog.Get("cli.msg.sweepPlanRow");
    public static string MsgSweepResultRow => StringCatalog.Get("cli.msg.sweepResultRow");
    public static string MsgSweepSummary => StringCatalog.Get("cli.msg.sweepSummary");
    public static string MsgSweepSummaryGroup => StringCatalog.Get("cli.msg.sweepSummaryGroup");
    public static string MsgSweepJson => StringCatalog.Get("cli.msg.sweepJson");
    public static string MsgSweepCanceled => StringCatalog.Get("cli.msg.sweepCanceled");
    public static string MsgSweepUnknownOption => StringCatalog.Get("cli.msg.sweepUnknownOption");
}
