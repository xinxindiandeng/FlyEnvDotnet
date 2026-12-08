using FlyEnv.Application.Sites;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.Pages.Global;
using FlyEnv.Ui.Pages.Modules;
using FlyEnv.Ui.ViewModels;
namespace FlyEnv.Ui.Composition;

/// <summary>
/// 页面注册表装配：全局页（Group=global）+ 模块页（module:&lt;flag&gt;）+ 扩展位。
/// 依赖经 <see cref="ShellContext"/> 一次传入，页面惰性创建（规避 Avalonia#17672）。
/// </summary>
public static class PageRegistrar
{
    /// <summary>装配全部页面（Order 决定全局菜单顺序；模块页按注册表生成）。</summary>
    public static IPageRegistry Build(ShellContext ctx)
    {
        var pages = new PageRegistry();

        // 自定义模块管理（图形化增删改；单例 VM——LRU 页缓存切回时保留编辑状态）。
        // exitAfterRestart：编辑页勾选「需要管理员权限」即出现「以管理员身份重启」入口，
        // 与模块页共用同一退出语义（新实例用独立管道，旧实例必须退出）。
        var customerManager = new CustomerModuleManagerViewModel(
            ctx.CustomerModules.Path, ctx.Registry, pages, ctx.Vm, ctx.CustomerRuntime, ctx.CustomerModules.All,
            exitAfterRestart: CustomerModulePage.ExitForElevatedRestart);

        // 全局页（侧边栏底部菜单 Group=global）。
        pages.Register(new PageDescriptor
        {
            Id = "global:service-overview", Title = UiStrings.OverviewTitle, Icon = IconGlyphs.Overview, Group = "global", Order = 10,
            Factory = () => new ServiceOverviewPage(new ServiceOverviewViewModel(ctx.Registry, ctx.ModuleRuntime, ctx.Events)),
        });

        // AI 助手（Ollama 流式对话；未注入 VM 时不注册——CLI/测试宿主无需该页）。
        if (ctx.AiChat is not null)
        {
            var ai = ctx.AiChat;
            pages.Register(new PageDescriptor
            {
                Id = "global:ai-chat", Title = UiStrings.AiTitle, Icon = IconGlyphs.Ai, Group = "global", Order = 12,
                Factory = () => new AiChatPage(ai),
            });
        }
        // 定时任务（cron 调度；未注入 VM 时不注册——CLI/测试宿主无需该页）。
        if (ctx.Cron is not null)
        {
            var cron = ctx.Cron;
            pages.Register(new PageDescriptor
            {
                Id = "global:cron", Title = UiStrings.CronTitle, Icon = IconGlyphs.Cron, Group = "global", Order = 13,
                Factory = () => new CronPage(cron),
            });
        }

        pages.Register(new PageDescriptor
        {
            Id = "global:customer-modules", Title = UiStrings.CustomerManage, Icon = IconGlyphs.Modules, Group = "global", Order = 15,
            Factory = () => new CustomerModulesPage(customerManager),
        });
        pages.Register(new PageDescriptor
        {
            Id = "global:startup-group", Title = UiStrings.SiteGroupTitle, Icon = IconGlyphs.Home, Group = "global", Order = 20,
            Factory = () => new StartupGroupPage(ctx.StartupGroups),
        });
        pages.Register(new PageDescriptor
        {
            Id = "global:settings", Title = UiStrings.SettingsGeneral, Icon = IconGlyphs.Settings, Group = "global", Order = 30,
            Factory = () => new SettingsPage(ctx.Settings, ctx.StartupGroups, ctx.Diagnostics, ctx.Audit, ctx.LogCenter, ctx.Events),
        });
        pages.Register(new PageDescriptor
        {
            Id = "global:diagnostics", Title = UiStrings.TabDiagnostics, Icon = IconGlyphs.Diagnostics, Group = "global", Order = 40,
            Factory = () => new DiagnosticsPage(ctx.Diagnostics, ctx.Events),
        });
        pages.Register(new PageDescriptor
        {
            Id = "global:audit", Title = UiStrings.TabAudit, Icon = IconGlyphs.Audit, Group = "global", Order = 50,
            Factory = () => new AuditPage(ctx.Audit),
        });
        pages.Register(new PageDescriptor
        {
            Id = "global:log-center", Title = UiStrings.MenuLogCenter, Icon = IconGlyphs.Logs, Group = "global", Order = 60,
            Factory = () => new LogCenterPage(ctx.LogCenter),
        });
        pages.Register(new PageDescriptor
        {
            Id = "global:update", Title = UiStrings.MenuUpdate, Icon = IconGlyphs.Update, Group = "global", Order = 70,
            Factory = () => new UpdatePage(ctx.Updates),
        });
        pages.Register(new PageDescriptor
        {
            Id = "global:about", Title = UiStrings.MenuAbout, Icon = IconGlyphs.About, Group = "global", Order = 80,
            Factory = () => new AboutPage(ctx.About),
        });

        // 模块页（module:{flag}；标题/图标/排序只从 ModuleDescriptor 派生）。
        // 自定义模块（IsCustomer）无包管理/平台档案，走专用页；其余走通用模块页。
        foreach (var descriptor in ctx.Registry.All)
        {
            var customer = descriptor.IsCustomer ? ctx.CustomerModules.Resolve(descriptor.Flag) : null;
            pages.Register(new PageDescriptor
            {
                Id = "module:" + descriptor.Flag.Name,
                Title = ModuleUiMeta.DisplayName(descriptor),
                Icon = string.Empty, // 模块行显示名派生标记，不用页面字形
                Group = "modules",
                Order = descriptor.Order,
                Category = descriptor.Category,
                Flag = descriptor.Flag,
                Factory = customer is not null
                    ? () => new CustomerModulePage(customer, ctx.CustomerRuntime, ctx.Terminal)
                    : () => new ModulePage(
                        descriptor, ctx.PackageManager, ctx.Platform, ctx.ModuleRuntime, ctx.Events, ctx.Store,
                        ctx.LogsDir, ctx.DownloadsDir, pages, ctx.ModulesDir),
            });
        }

        // 扩展位页（ext:site：WebServer 分类注入站点管理页签；经注册表 IsExtension 匹配）。
        pages.Register(new PageDescriptor
        {
            Id = "ext:site", Title = UiStrings.SiteTab, Icon = IconGlyphs.Site, Group = "extensions",
            Category = ModuleCategory.WebServer,
            IsExtension = true,
            Factory = () => new SiteExtensionPage(ctx.Sites),
        });

        // 扩展位页（ext:php-ext：PHP 模块注入扩展开关管理页签；FUNC-04 独特能力代表，Flag 精确匹配）。
        pages.Register(new PageDescriptor
        {
            Id = "ext:php-ext", Title = UiStrings.PhpExtTitle, Icon = IconGlyphs.PhpExtension, Group = "extensions",
            Flag = ModuleFlags.Php,
            IsExtension = true,
            Factory = () => new PhpExtensionPage(ctx.Store),
        });

        // 扩展位页（ext:phpmyadmin：MySQL 模块注入「一键建站」页签）。
        // 上游 FlyEnv 把这个能力放在 MySQL 工具栏；本项目落成同模块页的页签（对齐分类，不新增侧栏项）。
        // 依赖站点协调器 → 未注入时不注册（截图工具/测试宿主可只装配站点清单 VM）。
        if (ctx.SiteCoordinator is not null)
        {
            var siteCreator = new SiteCoordinatorSiteCreator(ctx.SiteCoordinator);
            pages.Register(new PageDescriptor
            {
                Id = "ext:phpmyadmin", Title = UiStrings.PmaTitle, Group = "extensions",
                Flag = ModuleFlags.Mysql,
                IsExtension = true,
                Factory = () => new PhpMyAdminPage(ctx.PackageManager, siteCreator, ctx.Platform),
            });
        }

        return pages;
    }
}
