using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Events;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Registry;
using FlyEnv.Application.Sites;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Composition;

/// <summary>
/// UI 组合根只读快照：窗口/外壳/页面装配所需的全部实例一次传入。
/// 页面注册表需读取其余依赖后装配，故用 <c>with</c> 两阶段补齐，避免 18 个属性逐个注入。
/// </summary>
public sealed record ShellContext
{
    public required MainViewModel Vm { get; init; }
    public required ShellViewModel Shell { get; init; }
    public required PackageManager PackageManager { get; init; }
    public required IPlatformInfo Platform { get; init; }
    public required ModuleRuntimeStore ModuleRuntime { get; init; }
    public required IEventBus Events { get; init; }
    public required IPackageStore Store { get; init; }
    public required string LogsDir { get; init; }
    public required string DownloadsDir { get; init; }

    /// <summary>
    /// 模块安装目录（判断"本地装没装"→ 模块页要不要摆配置/日志/扩展页签）。
    /// 空字符串=宿主未提供，模块页按"已安装"处理（宁可多显示一个空页签，也不要把入口藏掉）。
    /// </summary>
    public string ModulesDir { get; init; } = string.Empty;
    public required IModuleRegistry Registry { get; init; }
    public required DiagnosticsViewModel Diagnostics { get; init; }
    public required AuditQueryViewModel Audit { get; init; }
    public required SettingsViewModel Settings { get; init; }
    public required GlobalLogViewModel LogCenter { get; init; }
    public required UpdateViewModel Updates { get; init; }
    public required AboutViewModel About { get; init; }
    public required StartupGroupViewModel StartupGroups { get; init; }
    public required SiteManagementViewModel Sites { get; init; }

    /// <summary>
    /// 站点协调器（A15 数据面；null=不注册 phpMyAdmin 一键建站页）。
    /// <para>
    /// 可由 <see cref="Sites"/>（清单 VM）代替不了它：建站要写 hosts/渲染 conf/nginx -t，
    /// 全在协调器里。这里用可空是为了让不关心建站的宿主（截图工具、部分测试）不必造六件依赖。
    /// </para>
    /// </summary>
    public SiteCoordinator? SiteCoordinator { get; init; }

    /// <summary>自定义模块目录（customer-modules.json；默认空实例=未配置）。</summary>
    public CustomerModuleCatalog CustomerModules { get; init; } = CustomerModuleCatalog.Empty;

    /// <summary>自定义模块运行时（一次性执行 / 受管服务启停；null=自定义页只读展示）。</summary>
    public CustomerModuleRuntime? CustomerRuntime { get; init; }

    /// <summary>AI 助手 VM（null=不注册 AI 页；会话持久化到 ai-chats.json）。</summary>
    public AiChatViewModel? AiChat { get; init; }

    /// <summary>定时任务 VM（null=不注册 cron 页；任务持久化到 cron-jobs.json）。</summary>
    public CronViewModel? Cron { get; init; }

    /// <summary>内嵌终端会话工厂（null=不提供交互式执行入口）。</summary>
    public FlyEnv.Application.Terminal.TerminalSessionFactory? Terminal { get; init; }

    /// <summary>页面注册表（Build(ShellContext) 后经 with 补齐；构造窗口前必填）。</summary>
    public IPageRegistry PageRegistry { get; init; } = null!;

    /// <summary>
    /// 启动行为设置快照（settings.json 的启动相关键：自动启动服务 / 开机自启 /
    /// 自动检查更新 / 界面字体 / 代码字体）。窗口构造前需要读取，故随组合根一次传入。
    /// </summary>
    public LaunchSettings Launch { get; init; } = new();
}
