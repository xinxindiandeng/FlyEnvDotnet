using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FlyEnv.Application.Ai;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Cron;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Events;
using FlyEnv.Application.Execution;
using FlyEnv.Application.Terminal;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.Localization;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Hosts.Desktop;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Ui;
using FlyEnv.Ui.Composition;
using FlyEnv.Ui.Controls;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;
using TKCode.Arc;

// TKCode.Arc 也导出了同名 Button：页面装配/断言用的是 Avalonia 原控件，显式钉住。
using Button = Avalonia.Controls.Button;

namespace FlyEnv.Ui.Shots;

/// <summary>
/// 页面截图工具：在无显示环境下把真实视图渲染成 PNG（Avalonia.Headless + Skia 真绘制），
/// 并与基线做像素比对，把"布局对不对"从人眼评审升级为可重复的门禁。
/// <para>
/// 用法：
/// <c>dotnet run --project tools/FlyEnv.Ui.Shots -- out/screenshots</c>（只产图；已有基线时自动比对）<br/>
/// <c>... -- --update</c> 重新生成基线（改了界面、且差异确认是预期时）<br/>
/// <c>... -- --check</c> 强制比对，基线缺失即判红<br/>
/// <c>... -- --self-test</c> 只跑比对器自证（证明它真的会红，而不是永远绿）<br/>
/// <c>... -- --sweep</c> 模块巡检：把每个页面创建/激活一遍并汇总失败（不截图）<br/>
/// <c>... -- --flow</c> 全流程：用界面自己的命令跑通 nginx → php → mysql → phpMyAdmin 并做 HTTP 断言
/// </para>
/// </summary>
internal static partial class Program
{
    private const string Light = "light";
    private const string Dark = "dark";
    private const string Narrow = "narrow";

    [STAThread]
    private static int Main(string[] args)
    {
        // 截图与断言都必须先钉住 UI culture（与 tests/FlyEnv.Ui.Tests/TestCulture.cs 同一条理由）。
        // 页签标题来自 UiStrings → StringCatalog.Get(key) → 当前 UI culture；en-US 语言包里
        // ui.tab.service = "Services"。本工具的断言写的是中文页签名，基线也是中文画的，
        // 所以不钉住就等于"拿中文判据去考英文界面"：
        // 2026-12-06 实测 GitHub 的 windows runner（en-US）上 --smoke 直接崩在
        // 「模块页 module:nginx 上没有名为「服务管理」的页签」，而本机（zh-CN）37/37 通过。
        // 这是工具对宿主语言的隐式依赖，不是界面缺陷——钉住 culture 才是正确的修复方向。
        LanguagePacks.Apply(StringCatalog.DefaultCulture);
        if (!string.Equals(CultureInfo.CurrentUICulture.Name, StringCatalog.DefaultCulture, StringComparison.OrdinalIgnoreCase))
        {
            // Apply 对非法 culture 是静默保持原状的：真没钉住就要喊出来，
            // 否则下一个红又会是"页签不存在"这种把人带偏的错误。
            Console.Error.WriteLine(
                $"[shots] 警告：UI culture 未钉住为 {StringCatalog.DefaultCulture}（当前 {CultureInfo.CurrentUICulture.Name}），页签断言可能失效");
        }

        var options = Options.Parse(args);
        Directory.CreateDirectory(options.OutDir);

        // 自证不需要渲染：先跑，避免为了验证判定而白等一次截图。
        if (options.SmokeSelfTest)
            return SmokeSelfTest();

        // 真绘制（UseHeadlessDrawing=false + Skia）：否则截出来是空白位图，等于没验。
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .UseSkia()
            // 与桌面宿主同构：CodeEditor 依赖 Arc 注册；截图必须画的是线上同款编辑器。
            .UseArc(arc => arc.UseArcControls().UseArcCodeEditor()
                .WithTheme(t => t.Appearance(ArcAppearance.System).Accent(ArcAccentPreset.Neutral)))
            .With(new FontManagerOptions
            {
                // 中文必须有 CJK 字体，否则整屏方框——截图就失去验证意义。
                DefaultFamilyName = "Microsoft YaHei UI",
                FontFallbacks = new[] { new FontFallback { FontFamily = new FontFamily("Segoe UI") } },
            })
            .SetupWithoutStarting();

        // 自证要在平台起来之后：差异图落盘要用 WriteableBitmap 的平台实现。
        // 放在开窗之前跑——探针本身坏了（永远绿）比截图失败更危险，先证明它会红。
        if (options.SelfTest)
            return SelfTest();

        // 固定时钟：状态行带 HH:mm:ss，真实时间里两次渲染必然不同，
        // 不钉住就永远无法用"像素完全一致"作为门禁判据。
        var frozen = new DateTime(2026, 12, 1, 9, 30, 0, DateTimeKind.Local);
        DateTime Clock() => frozen;
        // cron 的「下次执行」用 DateTimeOffset 参与计算，与上面同一时刻（+08:00）。
        var frozenOffset = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(8));

        var workspace = PrepareWorkspace();
        var shots = new List<Shot>();

        string ShotPath(string name, string variant)
            => Path.Combine(options.OutDir, variant == Light ? name + ".png" : $"{name}.{variant}.png");

        void Add(string name, string variant, Window window)
            => shots.Add(new Shot(name, variant, Capture(window, ShotPath(name, variant))));

        // ⓪ 主窗口（整套外壳）：唯一一条走真实组合根 + DesktopComposition 的路径。
        // 为什么不用替身：主窗口依赖 18 项装配（注册表/包管理/平台/事件/运行态/各全局页 VM），
        // 手工拼一份"差不多"的依赖图，截出来的就不是线上界面——这正是本工具第一次跑时
        // 踩过的坑（少注依赖导致按钮整排消失，被误判成布局 bug）。故复用宿主同一份装配。
        var appDir = PrepareAppDir(workspace, options.Flow);
        var bootstrapper = new DesktopBootstrapper(new DesktopOptions
        {
            RunPath = appDir,
            // 独立管道名：即使本机正开着 FlyEnv，也不会撞单实例/端口（本工具不 StartAsync，仅防御）。
            PipeName = "flyenv-shots-" + Guid.NewGuid().ToString("N"),
        });

        // 运行态替身：包装真实协调器，只回答"谁在跑"，其余（启停/对账/忙碌）一律转发。
        // 为什么必须有它：侧栏的两种"运行中"标记（展开=行尾点、折叠=底块角标）只有真的
        // 有服务在跑时才绘制，而本工具不能起真实进程——于是这两种形态长期只有逻辑单测、
        // 没有像素证据（折叠角标压在 24px 底块上，是否居中、描边够不够，靠推断不算验证）。
        // 默认态=无服务运行，保证其余基线仍是"干净启动"的语义；只在专门的两组截图前打开。
        var runningFlag = ModuleFlags.Nginx;
        var runningStates = new RunningStateOverride(bootstrapper.Lifecycle, runningFlag);

        var composed = DesktopComposition.Build(bootstrapper, new LaunchSettings(), ReadAiFile, WriteAiFile, runningStates);
        var context = composed.Context;

        // 巡检模式：不建窗口、不截图（见 Sweep 的注释）。
        if (options.Sweep)
            return Sweep(context, bootstrapper);

        // 全流程模式：用界面自己的命令把 nginx→php→mysql→phpMyAdmin 真跑一遍（见 Flow 的注释）。
        if (options.Flow)
            return Flow(context, bootstrapper, options.OutDir);

        // 其他线路模式：崩溃自愈 / 运行态对账 / PHP 运行时 / MySQL 客户端 / 版本切换（见 Lines 的注释）。
        if (options.Lines)
            return Lines(context, bootstrapper, options.OutDir);

        var main = new MainWindow(context.Vm, context.Shell, context.PageRegistry);
        main.Show();
        Pump(Task.CompletedTask);
        Add("main-window", Light, main);

        // 通知横幅（2026-12-07）：此前 UserNotified 事件没有界面消费者，横幅只存在于单测里。
        // 取证必须走线上链路：事件 → 真实 EventBus → ShellViewModel（Dispatcher.Post 回 UI 线程）
        // → 横幅控件绘制。直接调 ShowNotification 只能证明"我让它显示它就显示"，证明不了订阅真的接上了。
        Pump(context.Events.PublishAsync(new UserNotified
        {
            Level = NotificationLevel.Warning,
            Title = "服务已暂停",
            Message = "nginx 已暂停（进程仍在，端口未释放）",
            Flag = runningFlag,
            Key = "runtime.paused:nginx",
        }, CancellationToken.None));
        var bannerDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!context.Shell.HasNotification && DateTime.UtcNow < bannerDeadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        if (!context.Shell.HasNotification)
            throw new InvalidOperationException(
                "[shots] 已发布 UserNotified 但横幅未出现：事件到了却没有界面消费者");
        Pump(Task.CompletedTask);
        Add("main-window-notification", Light, main);
        // 复位：横幅悬浮在内容区右上角，留着会让后面每张截图的语义都变成"有通知"。
        context.Shell.DismissNotification();
        Pump(Task.CompletedTask);

        // 主窗口内切页 + 截图：页面未注册则跳过（不制造"空图"假证据）。
        bool CapturePage(string pageId, string name, string variant)
        {
            if (context.PageRegistry.Find(pageId) is null)
            {
                Console.WriteLine("[shots] skip (未注册): " + pageId);
                return false;
            }
            main.Navigate(pageId);
            Pump(Task.CompletedTask);
            Add(name, variant, main);
            return true;
        }

        // 导航到模块页并"点开"指定标题的页签。用按钮点击（真实交互路径）而不是改 SelectedIndex：
        // 后者能证明"我以为内容会换"，证不了页签真的接上了内容工厂。
        // 只点不拍：给"拍完要把页签切回去"这类复原操作用（页面实例会被缓存，切走的页签不会自动复位）。
        bool ClickModuleTab(string pageId, string tabTitle)
        {
            if (context.PageRegistry.Find(pageId) is null)
            {
                Console.WriteLine("[shots] skip (未注册): " + pageId);
                return false;
            }
            main.Navigate(pageId);
            Pump(Task.CompletedTask);
            var host = main.GetVisualDescendants().OfType<Views.ModuleView>().FirstOrDefault();
            // 页签按钮在 SegmentControl 里：只在这个控件内部找，避免把模块页里
            // 「启动/停止」这类普通按钮也当成页签（它们的 Content 同样是字符串）。
            var segment = host?.GetVisualDescendants().OfType<SegmentControl>().FirstOrDefault();
            var tabs = (segment?.GetVisualDescendants().OfType<Button>() ?? Enumerable.Empty<Button>())
                .Select(b => b.Content as string)
                .OfType<string>()
                .ToList();
            var button = segment?.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => string.Equals(b.Content as string, tabTitle, StringComparison.Ordinal));
            if (button is null)
            {
                // 页签没出现就直接判红：静默跳过等于让首图变绿而缺陷仍在。
                // 错误里必须带上**实际页签名**：本轮 CI 红的真实原因是 UI culture 被宿主语言带成
                // en-US（页签叫 "Services"），而报错只说"没有「服务管理」"，看不出是语言问题。
                var actual = tabs.Count == 0 ? "（没有页签条）" : string.Join(" / ", tabs);
                throw new InvalidOperationException(
                    $"[shots] 模块页 {pageId} 上没有名为「{tabTitle}」的页签（实际页签：{actual}；" +
                    $"当前 UI culture：{CultureInfo.CurrentUICulture.Name}）");
            }
            button.Command?.Execute(button.CommandParameter);
            // SegmentControl 的按钮走 Click 事件（非 Command）：直接抬一个点击事件，等价于用户点击。
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(Task.Delay(120)); // 扩展页签惰性创建 + 首次读已装清单
            return true;
        }

        // 导航到模块页并把指定标题的页签"点开"再截图。
        bool CaptureModuleTab(string pageId, string tabTitle, string name, string variant)
        {
            if (!ClickModuleTab(pageId, tabTitle))
                return false;
            Add(name, variant, main);
            return true;
        }

        // 把设置页自己的滚动区滚到底 / 复位。
        // 为什么必须**限定在 SettingsView 内部**找：主窗口里第一个"内容比视口高"的 ScrollViewer
        // 是侧边栏列表——按全窗口 FirstOrDefault 去找，滚的是侧栏，后面十几张图的侧栏位置全变
        // （实测一次全红 21 张，差异全落在 x≤267 的侧栏区）。
        ScrollViewer SettingsScroller()
        {
            var view = main.GetVisualDescendants().OfType<Views.SettingsView>().FirstOrDefault()
                ?? throw new InvalidOperationException("[shots] 设置页未渲染，无法滚动取证");
            return view.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()
                ?? throw new InvalidOperationException("[shots] 设置页里没有滚动区，无法滚动取证");
        }

        // 为什么要滚：设置页的「下载目录」在首屏折叠线以下，直接截首页只能看到滚动条变短了
        // （旧基线对新基线：差异只有 90 个像素、全在滚动条上），新行本身一个像素都没证明。
        void ScrollSettingsTo(bool end)
        {
            var scroller = SettingsScroller();
            scroller.Offset = end
                ? new Vector(0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height))
                : default;
            Pump(Task.CompletedTask);
        }

        // 运行态开关：打开/关闭"nginx 正在运行"。
        // 关键点——不直接改 SidebarRow.ShowRunDot，而是走线上同一条链路：
        //   替身改查询结果 → EventBus 发 ServiceStatusChanged → MainViewModel.ApplyStatus
        //   → ModuleItem.OnStatusChanged → SidebarRow 转发 → 模板绘制。
        // 绕过链路的话，截到的只是"我以为界面会变成这样"，证明不了绑定真的通。
        void SetRunning(bool running, string shotName)
        {
            runningStates.Set(running
                ? new ServiceRuntimeEntry
                {
                    Flag = runningFlag,
                    Version = "1.27.0",
                    // 不真起进程：PID 借本工具自己的（它确实活着），避免别处按 PID 探测时指向幽灵进程。
                    Pid = Environment.ProcessId,
                    State = ServiceRunState.Running,
                    StartedAt = frozenOffset,
                    InstallPath = Path.Combine(appDir, "modules", runningFlag.Name),
                }
                : null);

            // 事件总线是异步派发（每订阅者独立通道 + 后台消费），PublishAsync 返回只代表"已入队"。
            Pump(context.Events.PublishAsync(new ServiceStatusChanged
            {
                Flag = runningFlag,
                State = running ? ServiceRunState.Running : ServiceRunState.Stopped,
            }, CancellationToken.None));

            // 等 UI 真的反映出目标状态再拍——拍早了就是"开关拨了、界面没动"的假图。
            var item = context.Vm.AllItems.First(i => i.Flag == runningFlag);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while ((item.Runtime is not null) != running && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }
            if ((item.Runtime is not null) != running)
                throw new InvalidOperationException(
                    $"[shots] 运行态未生效（{shotName}）：替身已置 {running}，模块项仍是相反状态——截图会变成假证据");

            // 状态栏的运行计数由窗口里的 DispatcherTimer 刷新；headless 下定时器不 tick，
            // 这里手工调同一个方法（不新造入口，计数与顶栏 ■/▶ 才是线上该有的样子）。
            context.Shell.RefreshSummary();
            Pump(Task.CompletedTask);
        }

        // 侧边栏列表是虚拟化的：nginx 在几十行之下，不滚到它那一行，圆点根本不会被绘制——
        // 第一版没滚，拍出来的"运行中"只有状态栏那句计数，行内标记是空的（等于假证据）。
        // 折叠/展开会重建行列表（VM 的 Rebuild），所以每次切换形态后都要重新定位。
        void ScrollSidebarTo(ModuleFlag target)
        {
            var list = main.GetVisualDescendants().OfType<ListBox>()
                .FirstOrDefault(l => l.Classes.Contains("sidebar"));
            if (list?.ItemsSource is not IEnumerable<SidebarRow> rows)
                throw new InvalidOperationException("[shots] 未找到侧边栏列表，无法定位行");

            var row = rows.FirstOrDefault(r => r.Module?.Flag == target)
                ?? throw new InvalidOperationException("[shots] 侧边栏里没有目标行：" + target);

            list.ScrollIntoView(row);
            Pump(Task.CompletedTask);
        }

        // ① 官方模块页（通用 5 页签 + 侧栏运行态）
        CapturePage("module:nginx", "main-window-module", Light);
        // ①-1 MySQL 模块页的 phpMyAdmin 扩展页签（ext:phpmyadmin，2026-12-03 新增）。
        // 必须真的把页签点开再拍：只截默认「服务」页签的话，"页签到底有没有、点开是不是空白"
        // 一件也没证明（FLY1505/FLY1511 的同类教训）。
        // 页签名用字面量：品牌名各语言一致，而 UiStrings 是 internal（仅对 Ui.Tests 开放）。
        CaptureModuleTab("module:mysql", "phpMyAdmin", "main-window-mysql-pma", Light);
        // ①-2 站点管理扩展页签（ext:site）——站点行新增的「编辑」列、编辑态的「取消」按钮
        // 是新交互，只有点开页签拍下来才算有像素证据（2026-12-03 站点可编辑）。
        CaptureModuleTab("module:nginx", "站点", "module-sites", Light);
        // 拍完切回默认页签：模块页实例会被注册表缓存，不切回去后面暗色/窄幅的
        // main-window-module 拍到的就是站点页——那不是预期差异，是拍摄顺序污染。
        ClickModuleTab("module:nginx", "服务管理");
        // ①-3 「未安装」的模块页形态（php 故意没建安装目录）：只留服务管理/包管理两个页签。
        // 这条规则如果只靠逻辑单测，界面上被人改回"五页签常驻"也不会有人发现。
        CapturePage("module:php", "module-not-installed", Light);
        // ② 设置页（分区导航 + 各分区内容）
        CapturePage("global:settings", "main-window-settings", Light);
        // ②-1 设置页滚到底：下载目录行（可编辑 + 当前生效路径 + "需重启"提示）在折叠线以下，
        // 不滚下去就没有像素证据（2026-12-03 下载目录可配置）。
        ScrollSettingsTo(end: true);
        Add("settings-paths", Light, main);
        // 复位：设置页实例会被缓存，不复位的话后面暗色那张拍到的就是滚动到底的形态。
        ScrollSettingsTo(end: false);
        // ②-1 服务总览（分类卡片 + 行内小号图标底块；此前没有截图为它背书）
        CapturePage("global:service-overview", "service-overview", Light);
        // ③ 自定义模块管理页（列表 + 编辑器 + 执行项行）
        CapturePage("global:customer-modules", "main-window-customer-manager", Light);
        // ④ 自定义模块运行页（执行项 / 配置 / 日志三页签，走真实注册路径）
        CapturePage("module:demo", "main-window-customer-module", Light);

        // ④-0 管理页编辑器里勾选「需要管理员权限」后的形态：
        // 头部应就地出现「以管理员身份重启」（用户不必先保存再去模块页找入口）。
        // 可见性由 VM 计算、按钮由绑定控制；"绑定写错→按钮静默消失"只有像素能证，
        // 与 sudo 徽章那组图同一理由。窗口在浅色段创建，深色段与浅色复位处各拍一张。
        var managerVm = new CustomerModuleManagerViewModel(
            Path.Combine(workspace.Dir, "customer-manager-shot.json"),
            context.Registry, context.PageRegistry, context.Vm,
            new CustomerModuleRuntime(new StubExecutor(), new StubElevationService(ElevationStatus.NotElevated)),
            Array.Empty<CustomerModuleDefinition>());
        managerVm.NewCommand.Execute(null);
        managerVm.EditId = "priv-tools";
        managerVm.EditLabel = "提权工具";
        managerVm.EditItems[0].Id = "hosts";
        managerVm.EditItems[0].Name = "改写 hosts";
        managerVm.EditItems[0].Command = "cmd /c copy /y hosts.bak %SystemRoot%\\System32\\drivers\\etc\\hosts";
        managerVm.EditItems[0].IsSudo = true;
        var managerWindow = ShowWindow(
            new CustomerModulesView(managerVm), "FlyEnv.NET · 自定义模块管理", 1000, 820);

        // ④-1 折叠态（268 → 64px，只剩图标列）：此前从未进基线，折叠后标记是否居中、
        // 行是否被 48px 内容宽裁掉，都没有像素证据。走真实折叠入口（与用户点折叠键同一条路径
        // 的 ToggleSidebarCommand → RequestToggleSidebar），不直接改控件宽度——后者截不到
        // "命令没被接上"这类真实故障。
        main.Navigate("global:startup-group");
        Pump(Task.CompletedTask);
        context.Shell.ToggleSidebarCommand.Execute(null);
        Pump(Task.CompletedTask);
        Add("main-window-folded", Light, main);
        // 复位：后续段落（深色/窄窗口）的截图仍须按展开态取，否则会连带改变它们的基线含义。
        context.Shell.ToggleSidebarCommand.Execute(null);
        Pump(Task.CompletedTask);

        // ⑤~⑦ 自定义模块页三页签（独立窗口，注入运行时与终端工厂）
        // 注入运行时与终端工厂：否则「执行」「终端」按钮会因 IsVisible 绑定为 false 而整排消失，
        // 截出来的图就无法证明"按钮布局正确"（第一次跑正是踩了这个坑）。
        var runtime = new CustomerModuleRuntime(new StubExecutor());
        var moduleVm = new CustomerModuleViewModel(
            workspace.Module,
            runtime,
            new TerminalSessionFactory(new ReplayHost()),
            Clock);
        var moduleView = new CustomerModuleView(moduleVm);
        var moduleWindow = ShowWindow(moduleView, "FlyEnv.NET · 自定义模块", 1000, 660);
        Pump(moduleVm.LoadConfigCommand.ExecuteAsync(null));
        Add("customer-module-items", Light, moduleWindow);

        // ⑧ 终端窗口（交互式执行；用回放宿主喂几行真实感输出，不启动真实进程）
        var terminalVm = new TerminalViewModel(
            new TerminalSessionFactory(new ReplayHost()),
            "Demo · 启动",
            "nginx -g \"daemon off;\"",
            post: action => action());
        var terminalWindow = new TerminalWindow(terminalVm)
        {
            Width = 860,
            Height = 540,
        };
        terminalWindow.Show();
        // 不再手动 StartCommand：窗口 Opened 已负责启动，手动再调会重跑一遍（输出重复）。
        Pump(Task.Delay(200));
        Console.WriteLine("[shots] terminal output lines = " + terminalVm.Output.Split('\n').Length);
        Add("terminal-window", Light, terminalWindow);

        // ⑨ AI 助手页（Ollama 对话 + 提示词模板；预置一段会话，不联网）
        var aiPath = Path.Combine(workspace.Dir, "ai-chats.json");
        var aiVm = new AiChatViewModel(aiPath, ReadAiFile, WriteAiFile, new OllamaClient(new HttpClient()));
        var aiView = new AiChatView(aiVm);
        var aiWindow = ShowWindow(aiView, "FlyEnv.NET · AI 助手", 1100, 700);
        Pump(aiVm.Ready);
        Add("ai-chat", Light, aiWindow);
        aiVm.Dispose();
        aiWindow.Close();

        // ⑩ 定时任务页（任务表 + 编辑区 + 输出面板；预置任务与日志，不启动调度循环）
        var (cronVm, cronWindow) = BuildCronWindow(workspace, frozenOffset);
        Add("cron", Light, cronWindow);
        cronVm.Dispose();
        cronWindow.Close();

        // ===== 深色形态：深层主题是"资源漏配"的高发区（某个 Brush 只写了浅色值，
        // 深色下就成了浅底浅字），单测与浅色截图都照不到。走真实 ThemeManager 切换。 =====
        ThemeManager.Apply(ThemeMode.Dark);
        Pump(Task.CompletedTask);
        // 重新导航一次：页面在构造时读 UiTheme.Current 取色，切主题后不重建会留着浅色画刷。
        main.Navigate("global:startup-group");
        Pump(Task.CompletedTask);
        Add("main-window", Dark, main);
        CapturePage("module:nginx", "main-window-module", Dark);
        // 深色形态的同一个扩展页签：新页面里的次要文案用 DynamicResource 取色，
        // 深色下若漏配就会浅底浅字（单测与浅色截图都照不到）。
        CaptureModuleTab("module:mysql", "phpMyAdmin", "main-window-mysql-pma", Dark);
        CapturePage("global:settings", "main-window-settings", Dark);
        CapturePage("global:service-overview", "service-overview", Dark);
        CapturePage("module:demo", "main-window-customer-module", Dark);
        // 管理页编辑器的提权入口：深色下按钮与说明文字是否仍可辨。
        Add("customer-manager-sudo", Dark, managerWindow);

        // 折叠态深色：折叠时只留 24px 底块，是"深色下对比度最容易掉到看不见"的形态
        // （底块 SurfaceAlt 与侧边栏底只差一档亮度，标记又只有 10px 字号）。
        main.Navigate("global:startup-group");
        Pump(Task.CompletedTask);
        context.Shell.ToggleSidebarCommand.Execute(null);
        Pump(Task.CompletedTask);
        Add("main-window-folded", Dark, main);
        context.Shell.ToggleSidebarCommand.Execute(null);
        Pump(Task.CompletedTask);

        // 配置编辑器深色：Arc 令牌主题需随应用主题切换，单独出图守住"深色下不是白底"。
        var darkModuleVm = new CustomerModuleViewModel(
            workspace.Module,
            runtime,
            new TerminalSessionFactory(new ReplayHost()),
            Clock);
        var darkModuleView = new CustomerModuleView(darkModuleVm);
        var darkModuleWindow = ShowWindow(darkModuleView, "FlyEnv.NET · 自定义模块", 1000, 660);
        Pump(darkModuleVm.LoadConfigCommand.ExecuteAsync(null));
        var darkTabs = darkModuleView.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
        if (darkTabs is not null)
        {
            darkTabs.SelectedIndex = 1;
            Pump(Task.CompletedTask);
            Add("customer-module-config", Dark, darkModuleWindow);
        }
        darkModuleVm.Dispose();
        darkModuleWindow.Close();

        // 徽章族深色：包列表的「已下载/已安装/来源」与服务的状态灯只在特定数据下出现，
        // 真实页面截图撞不到（本地包索引为空时列表无行）。这里直接把控件族摆出来——
        // 深色下"亮底+白字"的偏色只有看得到才修得掉，顺带成为像素基线的一部分。
        // 注意：同一个窗口实例在下面切回浅色后再截一张，用于证明「主题切换不重建也能正确变色」；
        // 若控件退回到构造期快照，浅色图会保留深色配色，肉眼与基线都能立刻发现。
        var badgeWindow = BuildBadgeWindow();
        Add("badges", Dark, badgeWindow);

        // 提权徽章深色：isSudo 执行项的「执行时弹 UAC」徽章是唯一"用户必须先知情再点执行"的形态，
        // 它还同时决定「以管理员身份重启」入口是否出现——配色与布局两头都只在 isSudo 数据下成立，
        // 真实页面截图撞不到（示例模块没有 isSudo 项）。与 badges 一样用同一窗口实例切主题再截一张。
        var (sudoVm, sudoWindow) = BuildSudoWindow(workspace, ElevationStatus.NotElevated, Clock);
        Add("customer-module-sudo", Dark, sudoWindow);

        // 诊断页深色：运行权限一行用 Brush.TextSecondary，深色下若漏配就会"深底深字"，
        // 而这条信息恰恰是权限类故障的第一个排查点，不能靠猜。
        var diagWindow = BuildDiagnosticsWindow(ElevationStatus.NotElevated, context.Events);
        Add("diagnostics", Dark, diagWindow);

        // 切回浅色后补页签 ⑥⑦（浅色三页签的完整证据链）
        ThemeManager.Apply(ThemeMode.Light);
        Pump(Task.CompletedTask);
        Add("badges", Light, badgeWindow);
        badgeWindow.Close();
        Add("customer-module-sudo", Light, sudoWindow);
        Add("diagnostics", Light, diagWindow);
        Add("customer-manager-sudo", Light, managerWindow);
        managerWindow.Close();
        var tabs = moduleView.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
        if (tabs is not null)
        {
            tabs.SelectedIndex = 1;
            Pump(Task.CompletedTask);
            Add("customer-module-config", Light, moduleWindow);

            tabs.SelectedIndex = 2;
            Pump(moduleVm.LoadLogCommand.ExecuteAsync(null));
            Add("customer-module-log", Light, moduleWindow);
        }

        // ===== 窄窗形态：MinWidth=720 是设计下限，正好是"最挤"的状态；
        // 宽屏下看不出的挤压/裁切在这里会显形（侧栏、顶栏、状态栏三段）。 =====
        main.Width = 760;
        main.Height = 520;
        Pump(Task.CompletedTask);
        main.Navigate("global:startup-group");
        Pump(Task.CompletedTask);
        Add("main-window", Narrow, main);
        CapturePage("module:nginx", "main-window-module", Narrow);

        // ===== 服务运行中的两种标记（收尾专节）=====
        // 为什么放最后：这两种形态必须先把侧边栏滚到运行中的那一行（nginx 在几十行之下，
        // 不滚动它根本不会被虚拟化列表实例化，圆点也就不会被绘制）。而滚动会给虚拟化列表
        // 留下 ScrollViewer 偏移与 extent 估算残差——实测"深色主窗口"因此差了 6 像素（滚动条拇指
        // 长度）、"深色折叠态"整列图标偏移。放在所有主窗口截图之后，这类残差就不可能污染别人的基线。
        //
        // 两种形态各自要看的东西：
        //   展开态 = 行尾 6px 圆点，占 Auto 列——要证明它出现时标题没有被挤坏；
        //   折叠态 = 叠在 24px 底块右上角的 7px 圆点，不占宽度——要证明它没把图标挤偏、没被裁切。
        main.Width = 1120;
        main.Height = 720;
        ThemeManager.Apply(ThemeMode.Light);
        Pump(Task.CompletedTask);
        main.Navigate("global:startup-group");
        Pump(Task.CompletedTask);
        SetRunning(true, "main-window-running");
        ScrollSidebarTo(runningFlag);
        Add("main-window-running", Light, main);
        context.Shell.ToggleSidebarCommand.Execute(null);
        Pump(Task.CompletedTask);
        ScrollSidebarTo(runningFlag);
        Add("main-window-folded-running", Light, main);
        // 深色同形：浅色通过不代表深色通过——深色里圆点压深色底块，对比关系正好相反。
        context.Shell.ToggleSidebarCommand.Execute(null);
        Pump(Task.CompletedTask);
        ThemeManager.Apply(ThemeMode.Dark);
        Pump(Task.CompletedTask);
        main.Navigate("global:startup-group");
        Pump(Task.CompletedTask);
        ScrollSidebarTo(runningFlag);
        Add("main-window-running", Dark, main);
        context.Shell.ToggleSidebarCommand.Execute(null);
        Pump(Task.CompletedTask);
        ScrollSidebarTo(runningFlag);
        Add("main-window-folded-running", Dark, main);
        context.Shell.ToggleSidebarCommand.Execute(null);
        Pump(Task.CompletedTask);
        SetRunning(false, "main-window-folded-running.dark");
        ThemeManager.Apply(ThemeMode.Light);
        Pump(Task.CompletedTask);

        terminalVm.Dispose();
        moduleVm.Dispose();
        sudoVm.Dispose();
        moduleWindow.Close();
        terminalWindow.Close();
        sudoWindow.Close();
        diagWindow.Close();

        foreach (var shot in shots)
            Console.WriteLine(shot.Path);

        // 输出目录里的旧图：场景改名/删除后，上一轮的 PNG 仍躺在 OutDir，
        // 于是"本次覆盖 N 个场景"的目录里会出现 N+1 张图——评审照目录数张数、
        // 或拿那张旧图当证据，都会得到错误结论。比对只遍历本次渲染出的 shot，
        // 所以这种残留**永远不会**让门禁变红，只能主动清（与基线侧的过期清理同一条理由）。
        PruneStaleOutputs(shots, options);

        // 基线目录存在即自动门禁：本地跑一次就知道"有没有改坏别的页面"。
        if (options.Update)
            return WriteBaseline(shots, options);

        if (options.Smoke)
            return Smoke(shots);

        if (options.Check || Directory.Exists(options.BaselineDir))
            return Check(shots, options);

        Console.WriteLine();
        Console.WriteLine("[shots] 基线不存在，跳过比对：" + options.BaselineDir);
        Console.WriteLine("[shots] 建立基线：dotnet run --project tools/FlyEnv.Ui.Shots -- --update");
        return 0;

        // AI 页的文件替身：直接读写临时目录里的 ai-chats.json（截图前已预置会话）。
        Task<string> ReadAiFile(string path, CancellationToken ct)
            => Task.FromResult(File.Exists(path) ? File.ReadAllText(path) : "{}");

        Task WriteAiFile(string path, string text, CancellationToken ct)
        {
            File.WriteAllText(path, text);
            return Task.CompletedTask;
        }
    }

    // ===== 模块巡检（--sweep） =====

    /// <summary>
    /// 把每个已注册页面创建、加载视图、激活一遍并汇总失败（不截图、不启动任何服务）。
    /// </summary>
    /// <remarks>
    /// 为什么不靠"逐个 Navigate"巡检：<see cref="NavigationService.Navigate"/> 对异常是**吞掉**的
    /// ——降级成占位页、只落一条日志。那样巡检会全绿，实际什么都没测到。这里直接调
    /// <c>Factory()</c> + <c>View</c> + <c>OnActivated()</c>，让异常原样冒出来。
    /// <para>
    /// 73 个模块页共用同一个 <c>ModulePage</c>，但"已装版本 / 配置 / 日志 / 环境贡献"走的是各模块
    /// 自己的实现——这正是逐个跑一遍的价值：某个模块的路径写错，只有它那一页会红。
    /// </para>
    /// </remarks>
    /// <param name="context">外壳上下文（页面注册表来源）。</param>
    /// <param name="bootstrapper">组合根（模块描述符来源）。</param>
    /// <returns>0=全部通过；1=有失败项。</returns>
    private static int Sweep(ShellContext context, DesktopBootstrapper bootstrapper)
    {
        var descriptors = bootstrapper.RegisteredDescriptors;
        var pages = context.PageRegistry.All();
        var failures = new List<string>();

        Console.WriteLine();
        Console.WriteLine($"## 模块巡检：{descriptors.Count} 个模块 / {pages.Count} 个页面");
        Console.WriteLine();
        Console.WriteLine("| 页面 | 结论 | 耗时 |");
        Console.WriteLine("| :--- | :--- | ---: |");

        foreach (var descriptor in pages)
        {
            var watch = Stopwatch.StartNew();
            IPageComponent? page = null;
            try
            {
                page = descriptor.Factory();
                _ = page.View;      // 构造只建 VM；取 View 才真正加载 XAML
                page.OnActivated(); // 触发数据装载（已装版本 / 配置 / 日志）
                DrainJobs();
                Console.WriteLine($"| `{descriptor.Id}` | OK | {watch.ElapsedMilliseconds} ms |");
            }
            catch (Exception ex)
            {
                failures.Add($"{descriptor.Id} :: {ex.GetType().Name}: {ex.Message}");
                Console.WriteLine($"| `{descriptor.Id}` | **FAIL** | {watch.ElapsedMilliseconds} ms |");
            }
            finally
            {
                // 页面会订阅事件/定时器：巡检也要走完整生命周期，否则后面的页继承脏状态。
                try
                {
                    page?.OnDeactivated();
                }
                catch (Exception ex)
                {
                    failures.Add($"{descriptor.Id} :: OnDeactivated 抛 {ex.GetType().Name}: {ex.Message}");
                }

                try
                {
                    page?.Dispose();
                }
                catch (Exception ex)
                {
                    failures.Add($"{descriptor.Id} :: Dispose 抛 {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        // ② 生命周期入口：未安装时必须"干净地拒绝"，而不是抛异常或半启动。
        //    这条走的是用户点"启动"的真实入口（UI/CLI/MCP 共用同一个 StartAsync）——
        //    73 个模块的实现各不相同，任何一个把"未安装"当成异常抛出来，界面上就是一次崩溃。
        Console.WriteLine();
        Console.WriteLine("| 模块 | 启动探针（未安装） | 耗时 |");
        Console.WriteLine("| :--- | :--- | ---: |");
        foreach (var descriptor in descriptors)
        {
            var watch = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var probe = bootstrapper.Lifecycle.StartAsync(descriptor.Flag, "0.0.0", OperationSource.User, cts.Token);
            Pump(probe);
            try
            {
                // 已 Pump 到完成，这里的 GetResult 不会阻塞（工具不在分析器覆盖范围内，无 FLY1001 顾虑）。
                var result = probe.GetAwaiter().GetResult();
                if (result.Succeeded)
                    failures.Add($"{descriptor.Flag.Name} :: 未安装却报告启动成功");
                else if (result.Error is null)
                    failures.Add($"{descriptor.Flag.Name} :: 启动失败但没有错误信封（界面无从提示）");

                if (bootstrapper.Lifecycle.GetRuntimeState(descriptor.Flag) is not null)
                    failures.Add($"{descriptor.Flag.Name} :: 启动被拒却留下运行态登记");

                Console.WriteLine(
                    $"| `{descriptor.Flag.Name}` | 拒绝（{result.Error?.Code.Code ?? "?"}） | {watch.ElapsedMilliseconds} ms |");
            }
            catch (OperationCanceledException)
            {
                failures.Add($"{descriptor.Flag.Name} :: 启动探针 5s 未返回（疑似在等下载/等锁）");
            }
            catch (Exception ex)
            {
                failures.Add($"{descriptor.Flag.Name} :: StartAsync 抛 {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 元数据完整性：模块注册了却没有页面 = 侧栏能点开、内容却是占位。
        foreach (var descriptor in descriptors)
        {
            var id = "module:" + descriptor.Flag.Name;
            var page = context.PageRegistry.Find(id);
            if (page is null)
                failures.Add($"{id} :: 模块已注册但没有页面");
            else if (string.IsNullOrWhiteSpace(page.Title))
                failures.Add($"{id} :: 页面标题为空");
        }

        Console.WriteLine();
        if (failures.Count == 0)
        {
            Console.WriteLine($"[sweep] 通过：{pages.Count} 个页面全部创建/激活成功，{descriptors.Count} 个模块均有页面。");
            return 0;
        }

        Console.WriteLine($"[sweep] 失败 {failures.Count} 项：");
        foreach (var failure in failures)
            Console.WriteLine("  - " + failure);
        return 1;
    }

    // ===== 基线：写入 / 比对 =====

    /// <summary>
    /// 清掉 OutDir 顶层本轮没有产出的旧截图（子目录 <c>diff/</c> 由 Check 自己管）。
    /// </summary>
    /// <remarks>
    /// 为什么需要：<see cref="Check"/> 遍历的是**本次渲染出的 shots**，不遍历目录，
    /// 因此"截图有 41 张、基线 40 张"这种不一致永远不会被判失败——它不是门禁变红，
    /// 而是门禁根本没看过那张图。留下的唯一后果是人在评审时多数一张、或把过期图当证据。
    /// 与 <see cref="WriteBaseline"/> 清理过期基线是同一件事的两侧。
    /// <para>
    /// 两个安全边界：①OutDir 与 BaselineDir 相同时不清（否则等于替用户删基线，
    /// 而诸如图片本身是否该存在应由 --update 决定）；②只删 <c>*.png</c> 且仅在顶层，
    /// 不递归、不碰用户可能放进去的说明文件。
    /// </para>
    /// </remarks>
    private static void PruneStaleOutputs(List<Shot> shots, Options options)
    {
        var outFull = Path.GetFullPath(options.OutDir);
        if (string.Equals(outFull, Path.GetFullPath(options.BaselineDir), StringComparison.OrdinalIgnoreCase))
            return;
        if (!Directory.Exists(options.OutDir))
            return;

        var live = shots.Select(s => s.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.GetFiles(options.OutDir, "*.png"))
        {
            if (live.Contains(Path.GetFileName(path)))
                continue;
            try
            {
                File.Delete(path);
                Console.WriteLine("[shots] 清理上轮残留截图 " + Path.GetFileName(path));
            }
            catch (IOException)
            {
                // 被看图工具占用时留着：它是过期图，不影响本次判定，也不必让门禁失败。
                Console.Error.WriteLine("[shots] 残留截图被占用，未能清理：" + Path.GetFileName(path));
            }
        }
    }

    private static int WriteBaseline(List<Shot> shots, Options options)
    {
        Directory.CreateDirectory(options.BaselineDir);
        foreach (var shot in shots)
        {
            var target = Path.Combine(options.BaselineDir, shot.FileName);
            File.Copy(shot.Path, target, overwrite: true);
            Console.WriteLine("[baseline] 写入 " + target);
        }

        // 清掉本次没有产出的旧基线（页面改名/删除后残留的基线会让门禁永远挂在幽灵页上）。
        var live = shots.Select(s => s.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stale = Directory.GetFiles(options.BaselineDir, "*.png")
            .Where(p => !live.Contains(Path.GetFileName(p)))
            .ToArray();
        foreach (var path in stale)
        {
            File.Delete(path);
            Console.WriteLine("[baseline] 清理过期 " + Path.GetFileName(path));
        }

        Console.WriteLine($"[baseline] 完成：{shots.Count} 张（{options.BaselineDir}）");
        return 0;
    }

    private static int Check(List<Shot> shots, Options options)
    {
        if (!Directory.Exists(options.BaselineDir))
        {
            Console.Error.WriteLine("[check] 基线目录不存在：" + options.BaselineDir);
            return 1;
        }

        var diffDir = Path.Combine(options.OutDir, "diff");
        // 清掉上一轮的差异图：否则"这次全绿"的目录里还躺着上次的红图，
        // 评审时会把过期证据当成当前回归（比不生成更有害）。
        if (Directory.Exists(diffDir))
        {
            try { Directory.Delete(diffDir, recursive: true); }
            catch (IOException) { /* 目录被占用时保留，最多是过期图，不影响判定 */ }
        }

        var failures = 0;
        var rows = new List<string>();

        foreach (var shot in shots)
        {
            var baselinePath = Path.Combine(options.BaselineDir, shot.FileName);
            if (!File.Exists(baselinePath))
            {
                failures++;
                rows.Add($"| {shot.FileName} | 缺基线 | - | - | - | - | - |");
                continue;
            }

            using var baseBitmap = new Bitmap(baselinePath);
            using var newBitmap = new Bitmap(shot.Path);
            var stats = FrameDiff.Compare(FramePixels.From(baseBitmap), FramePixels.From(newBitmap));
            // 结论用 ASCII：控制台按 GBK 解码时 ✅/❌ 会显示成 ?，报告就失去判读价值。
            var verdict = stats.IsAcceptable() ? "PASS" : "FAIL";
            if (!stats.IsAcceptable())
            {
                failures++;
                var diffPath = Path.Combine(diffDir, Path.GetFileNameWithoutExtension(shot.FileName) + ".diff.png");
                FrameDiff.WriteMarked(diffPath, FramePixels.From(baseBitmap), FramePixels.From(newBitmap), stats);
                rows.Add($"| {shot.FileName} | {verdict} | {stats.DifferentPixels} | {stats.Ratio:P3} | {stats.Box} | {stats.Density:P0} | {diffPath} |");
            }
            else
            {
                rows.Add($"| {shot.FileName} | {verdict} | {stats.DifferentPixels} | {(stats.Identical ? "0" : stats.Ratio.ToString("P3", CultureInfo.InvariantCulture))} | {(stats.Identical ? "-" : stats.Box)} | {(stats.Identical ? "-" : stats.Density.ToString("P0", CultureInfo.InvariantCulture))} | - |");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"## 视觉回归（基线：{options.BaselineDir}）");
        Console.WriteLine();
        Console.WriteLine("| 截图 | 结论 | 差异像素 | 占比 | 差异区域 | 框内密度 | 差异图 |");
        Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- |");
        foreach (var row in rows)
            Console.WriteLine(row);

        Console.WriteLine();
        if (failures == 0)
        {
            Console.WriteLine($"[check] 通过：{shots.Count} 张全部匹配基线。");
            return 0;
        }

        Console.Error.WriteLine($"[check] 失败：{failures}/{shots.Count} 张与基线不一致。");
        Console.Error.WriteLine("[check] 若差异是本次改动的预期结果：dotnet run --project tools/FlyEnv.Ui.Shots -- --update");
        return 1;
    }

    // ===== 渲染冒烟（--smoke）：只证明"每页都渲染出了内容"，不比对像素 =====

    /// <summary>
    /// 渲染冒烟：每张图必须有合理尺寸、且不是一片纯色。
    /// <para>
    /// 与 <see cref="Check"/> 的分工：<c>--check</c> 比像素基线（能发现"按钮挪了 2px"），
    /// 但它依赖开发机的字体/DPI/渲染栈——在 GitHub runner 上必然不一致，那种红是环境噪声。
    /// <c>--smoke</c> 只守"XAML 能加载、样式能解析、每页能画出东西"，这在任何机器上都成立，
    /// 因此可以放心当 CI 的阻塞门禁。像素回归留给本地 <c>--check</c> 与人工评审。
    /// </para>
    /// </summary>
    private static int Smoke(List<Shot> shots)
    {
        var failures = 0;
        var rows = new List<string>();

        foreach (var shot in shots)
        {
            using var bitmap = new Bitmap(shot.Path);
            var frame = FramePixels.From(bitmap);
            var colors = DistinctColors(frame);

            var ok = IsRenderable(frame.Width, frame.Height, colors);
            if (!ok)
                failures++;

            rows.Add($"| {shot.FileName} | {(ok ? "PASS" : "FAIL")} | {frame.Width}x{frame.Height} | {colors} |");
        }

        Console.WriteLine();
        Console.WriteLine("## 渲染冒烟（不比对基线）");
        Console.WriteLine();
        Console.WriteLine("| 截图 | 结论 | 尺寸 | 颜色数 |");
        Console.WriteLine("| --- | --- | --- | --- |");
        foreach (var row in rows)
            Console.WriteLine(row);

        Console.WriteLine();
        if (failures == 0)
        {
            Console.WriteLine($"[smoke] 通过：{shots.Count} 张均渲染出内容。");
            return 0;
        }

        Console.Error.WriteLine($"[smoke] 失败：{failures}/{shots.Count} 张疑似空白或尺寸异常。");
        return 1;
    }

    /// <summary>
    /// 渲染是否"有内容"：尺寸合理 + 颜色足够多。
    /// <para>阈值依据：页面最小尺寸远大于 200x120；正常界面至少有背景、文字、边框三种颜色，
    /// 实测 37 张图最低 35 种。空白位图（渲染失败/尺寸塌陷）会同时踩中这两条。</para>
    /// </summary>
    private static bool IsRenderable(int width, int height, int colors)
        => width >= 200 && height >= 120 && colors >= 8;

    // 冒烟判定自证：证明这条门禁**会红**，而不是永远绿。
    // 与 --self-test 同款理由——门禁最危险的失败模式是"它从来不报错"。
    private static int SmokeSelfTest()
    {
        var cases = new (int W, int H, int Colors, bool Expect, string Name)[]
        {
            (1120, 720, 64, true, "正常页面"),
            (1120, 720, 1, false, "纯色位图（渲染空白）"),
            (0, 0, 64, false, "尺寸塌陷"),
            (100, 50, 64, false, "尺寸过小"),
            (1120, 720, 7, false, "颜色数不足（只有背景+零星像素）"),
            (200, 120, 8, true, "边界刚好达标"),
        };

        var failures = 0;
        foreach (var c in cases)
        {
            var actual = IsRenderable(c.W, c.H, c.Colors);
            var ok = actual == c.Expect;
            if (!ok) failures++;
            Console.WriteLine(
                $"[smoke-self-test] {(ok ? "OK  " : "BAD ")} {c.Name}: {c.W}x{c.H}/{c.Colors}色 → {actual}（期望 {c.Expect}）");
        }

        Console.WriteLine();
        if (failures == 0)
        {
            Console.WriteLine("[smoke-self-test] 通过：判定对空白/塌陷/过小都能判红。");
            return 0;
        }
        Console.Error.WriteLine($"[smoke-self-test] 失败：{failures} 条判定不符预期。");
        return 1;
    }

    // 采样统计不同颜色数（上限 64）：只看"有没有内容"，不需要精确像素。
    private static int DistinctColors(FramePixels frame)
    {
        var seen = new HashSet<uint>();
        var step = Math.Max(1, frame.Width * frame.Height / 4096); // 最多采 4096 个点
        for (var i = 0; i < frame.Width * frame.Height; i += step)
        {
            var y = i / frame.Width;
            var x = i % frame.Width;
            var offset = y * frame.Stride + x * 4;
            if (offset + 3 >= frame.Pixels.Length)
                break;
            var color = (uint)(frame.Pixels[offset] | frame.Pixels[offset + 1] << 8
                               | frame.Pixels[offset + 2] << 16 | frame.Pixels[offset + 3] << 24);
            seen.Add(color);
            if (seen.Count >= 64)
                return seen.Count;
        }
        return seen.Count;
    }

    // ===== 比对器自证：证明它"会红"，否则门禁永远是绿的也没人知道 =====

    private static int SelfTest()
    {
        var failures = new List<string>();
        const int w = 64;
        const int h = 48;

        static FramePixels Make(int width, int height, byte r, byte g, byte b)
        {
            var stride = width * 4;
            var px = new byte[stride * height];
            for (var i = 0; i + 3 < px.Length; i += 4)
            {
                px[i] = b;
                px[i + 1] = g;
                px[i + 2] = r;
                px[i + 3] = 255;
            }
            return new FramePixels(px, width, height, stride, Avalonia.Platform.PixelFormat.Bgra8888);
        }

        // 1) 同一张图必须判"完全一致"——否则每次运行都会假红。
        var a = Make(w, h, 200, 200, 200);
        var same = FrameDiff.Compare(a, a);
        if (!same.Identical || same.MaxChannelDelta != 0)
            failures.Add($"相同图应为 0 差异，实际 {same.DifferentPixels} 像素 / delta {same.MaxChannelDelta}");

        // 2) 改动 10x10 区块必须被检出，且包围盒落在改动处（能定位 = 能修）。
        var b1 = Make(w, h, 200, 200, 200);
        for (var y = 10; y < 20; y++)
            for (var x = 20; x < 30; x++)
            {
                var o = y * b1.Stride + x * 4;
                b1.Pixels[o] = 0;
                b1.Pixels[o + 1] = 0;
                b1.Pixels[o + 2] = 0;
            }
        var moved = FrameDiff.Compare(a, b1);
        if (moved.DifferentPixels != 100)
            failures.Add($"10x10 改动应检出 100 像素，实际 {moved.DifferentPixels}");
        if (moved.MinX != 20 || moved.MinY != 10 || moved.MaxX != 29 || moved.MaxY != 19)
            failures.Add($"包围盒应为 (20,10)-(29,19)，实际 {moved.Box}");
        if (moved.IsAcceptable())
            failures.Add("100/3072 像素的成块改动被判为可接受——门禁过松");

        // 3) 容差内的舍入差不该报红，但也不能把 delta 记成 0（报告要如实）。
        var b2 = Make(w, h, 200, 200, 200);
        b2.Pixels[0] = (byte)(200 + FrameDiff.ChannelTolerance);
        var noise = FrameDiff.Compare(a, b2);
        if (!noise.Identical)
            failures.Add($"容差内的单通道差应视为一致，实际检出 {noise.DifferentPixels}");
        if (noise.MaxChannelDelta != FrameDiff.ChannelTolerance)
            failures.Add($"噪声图的 MaxChannelDelta 应为 {FrameDiff.ChannelTolerance}，实际 {noise.MaxChannelDelta}");

        // 4) 尺寸变化必须判红（"形态变了"不能被当成"没差异"）。
        var resized = FrameDiff.Compare(a, Make(w + 8, h, 200, 200, 200));
        if (resized.IsAcceptable())
            failures.Add("尺寸变化被判为可接受——门禁漏判");

        // 5) 差异图必须真的落盘且能被重新解码（评审要靠它定位）。
        //    不能用"文件大小 > 1KB"当判据：64x48 的纯色图压缩后只有几百字节，那是合法 PNG。
        var diffPath = Path.Combine(Path.GetTempPath(), "flyenv-shots-selftest-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            FrameDiff.WriteMarked(diffPath, a, b1, moved);
            if (!File.Exists(diffPath))
            {
                failures.Add("差异图未写出");
            }
            else
            {
                using var decoded = new Bitmap(diffPath);
                if (decoded.PixelSize.Width != b1.Width || decoded.PixelSize.Height != b1.Height)
                    failures.Add($"差异图尺寸错误：{decoded.PixelSize.Width}x{decoded.PixelSize.Height}，应为 {b1.Width}x{b1.Height}");
            }
        }
        finally
        {
            if (File.Exists(diffPath))
                File.Delete(diffPath);
        }

        if (failures.Count == 0)
        {
            Console.WriteLine("[self-test] 通过：相同/局部改动/容差噪声/尺寸变化/差异图 5 项判据均符合预期。");
            return 0;
        }

        foreach (var failure in failures)
            Console.Error.WriteLine("[self-test] 失败：" + failure);
        return 1;
    }

    // 截图工作区根目录：与环境变量无关的固定位置。
    // 为什么不能用 Path.GetTempPath()：界面上要显示配置文件的绝对路径（模块页副标题、
    // 设置页运行目录、AI 页会话文件），而 TEMP 的"写法"是可变的——门禁脚本导出的
    // 是 /g/... 形态、手动 export 的是 G:/... 形态，两种都会原样渲染进图里，
    // 于是同一份代码在不同调用方式下截出两张不同的图。这是工具自身的不确定性，
    // 必须在建基线之前消掉（靠调高阈值掩盖只会把真回归一起放过）。
    private static string ShotsRoot()
    {
        try
        {
            var drive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var dir = Path.Combine(drive, "flyenv-ui-shots");
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 系统盘根不可写（非管理员 + 受控策略）：退回 LocalAppData，仍与 TEMP 无关。
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FlyEnv.Ui.Shots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    // 主窗口的运行目录：固定名字 + 覆盖写，而不是每次 new Guid。
    // 代价：本工具不可并行运行（同一时刻只有一个实例）；截图本来就该串行。
    // flowMode=true 时**不能**做截图用的那套准备：
    //  · EnsureInstalledModules 会整目录清空 modules/ 再建两个空版本目录（截图要的是"已安装"的
    //    假形态），而流程模式需要的是真包——被清掉就变成"索引说已装、目录却是空的"，
    //    启动直接以「缺少 conf/nginx.conf」失败（实测踩到）。
    //  · 截图用的 sites.json 里预置了 demo.test:80，会与流程要建的 phpMyAdmin 站点抢 80 端口，
    //    建站被端口冲突拒掉。流程模式改为空站点库。
    private static string PrepareAppDir(Workspace workspace, bool flowMode = false)
    {
        // 两个目录**必须分开**：截图模式会整目录清空 modules/ 再建两个空版本目录，
        // 而流程模式需要的是真包（清掉就变成"索引说已装、目录却是空的"）。
        // 放一起会互相踩：跑一次截图就把流程装好的 300MB 模块删掉，下次流程又得重下。
        var dir = Path.Combine(ShotsRoot(), flowMode ? "flow-app" : "app");
        Directory.CreateDirectory(dir);
        CustomerModuleStore.Save(
            Path.Combine(dir, CustomerModuleStore.FileName),
            new[] { workspace.Module });

        if (flowMode)
        {
            File.WriteAllText(Path.Combine(dir, "sites.json"), "[]");
            return dir;
        }

        EnsureInstalledModules(dir);
        // 站点库：给「站点」页签一张**有数据**的表。空列表时页面只画"新建站点"表单，
        // 表格连同行尾的「编辑」按钮都不存在——那样截出来的图对"能不能编辑"毫无证明力。
        File.WriteAllText(Path.Combine(dir, "sites.json"), Text("""
            [
              {
                "name": "demo.test",
                "root": "C:\\flyenv-ui-shots\\www",
                "type": "php",
                "phpVersion": "8.3",
                "port": 80,
                "sslPort": 443,
                "alias": []
              }
            ]
            """));
        return dir;
    }

    // 「已安装」的磁盘形态：模块页的配置/日志/扩展页签（站点、phpMyAdmin、PHP 扩展）
    // 只有在 modules/<flag>/<version>/ 真的存在时才显示（见 ModuleInstallProbe）。
    // 不建这些目录，本工具就再也截不到那几张图——而它们正是扩展页签唯一的像素证据。
    // 只建空版本目录：本工具不解析里面的可执行文件，也不做包索引对账（那是数据面的事）。
    //
    // **php 故意不建**：需要一个"未安装"的模块页来固定「只留服务管理/包管理两个页签」的形态，
    // 否则这条新规则只有逻辑单测、没有像素证据（本文件下一次改动就可能悄悄把它改回去）。
    private static void EnsureInstalledModules(string appDir)
    {
        var modulesRoot = Path.Combine(appDir, "modules");

        // 先整体清空：app 目录是固定名字（不可并行），上一轮建过的目录会留在这里。
        // 不清的话"php 未安装"这个用例在第二次运行就失效了——实测第一次跑完
        // modules/php/8.4.28 还在，php 页照样六个页签，截图与预期完全相反。
        try
        {
            if (Directory.Exists(modulesRoot))
                Directory.Delete(modulesRoot, recursive: true);
        }
        catch (IOException)
        {
            // 目录被占（极少见）：下面的 Ensure 仍会补齐需要的目录，不因此中断截图。
        }

        var installed = new (string Flag, string Version)[]
        {
            ("nginx", "1.27.0"),
            ("mysql", "8.4.13"),
        };
        foreach (var (flag, version) in installed)
            Directory.CreateDirectory(Path.Combine(modulesRoot, flag, version));
    }

    // 行尾归一：C# 原始字符串字面量保留**源文件**的行尾，而源文件的行尾会被编辑器/脚本
    // 悄悄改掉（本工具实测：一次 python 文本模式改写把 Program.cs 从 LF 变成 CRLF，
    // 配置编辑器状态栏随即从「181 B · LF」变成「191 B · CRLF」，像素门禁立刻报红）。
    // 截图内容不能依赖"谁用什么工具改过源码"，所以写盘前统一成 LF。
    private static string Text(string raw) => raw.Replace("\r\n", "\n");

    // 建一个固定工作区：模块定义 + 一个 JSON 配置 + 一个日志，保证三个页签都有内容可看。
    private static Workspace PrepareWorkspace()
    {
        var dir = Path.Combine(ShotsRoot(), "workspace");
        Directory.CreateDirectory(dir);

        var configPath = Path.Combine(dir, "app.json");
        File.WriteAllText(configPath, Text("""
            {
              "server": {
                "listen": 8080,
                "hosts": ["example.test", "api.example.test"],
                "gzip": true
              },
              "logging": {
                "level": "info",
                "file": "/var/log/app.log"
              }
            }
            """));

        var logPath = Path.Combine(dir, "app.log");
        File.WriteAllLines(logPath, new[]
        {
            "[2026-12-01 00:10:01] [info] 启动服务 listen=8080",
            "[2026-12-01 00:10:01] [info] 已加载 2 个站点",
            "[2026-12-01 00:10:02] [warn] 证书将于 7 天后过期",
            "[2026-12-01 00:10:05] [info] healthz 200 1.2ms",
        });

        // AI 页预置会话：真实对话形态（用户提问 + 助手建议），不联网、不启动进程。
        File.WriteAllText(Path.Combine(dir, "ai-chats.json"), Text("""
            {
              "version": 1,
              "serverUrl": "http://127.0.0.1:11434",
              "model": "qwen2.5:7b",
              "sessions": [
                {
                  "id": "s1",
                  "title": "Nginx 502 排查",
                  "prompt": "你是 FlyEnv 的开发环境助手。",
                  "updatedAt": "2026-12-01T00:50:00+08:00",
                  "messages": [
                    { "role": "user", "content": "站点访问返回 502，Nginx 日志里是 connect() failed (111: Connection refused)" },
                    { "role": "assistant", "content": "502 表示 Nginx 连不上上游。按顺序排查：\n1. 上游进程是否在跑：`php -v` 与站点使用的 PHP-FPM 是否启动；\n2. 监听地址是否匹配：`fastcgi_pass` 指向 127.0.0.1:9000，确认 FPM 的 listen 一致；\n3. 端口占用：`netstat -ano | findstr 9000`；\n4. 若刚改过配置，记得重载：`php-fpm -t && php-fpm -R`。", "model": "qwen2.5:7b" }
                  ]
                },
                {
                  "id": "s2",
                  "title": "新会话",
                  "prompt": "",
                  "updatedAt": "2026-12-01T00:20:00+08:00",
                  "messages": []
                }
              ],
              "prompts": [ { "id": "p1", "name": "站点排障", "content": "按 现象 → 日志 → 配置 → 修复 四步回答。" } ]
            }
            """));

        var module = new CustomerModuleDefinition
        {
            Id = "demo",
            Label = "示例模块",
            ConfigPaths = new[] { new CustomerPathEntry { Name = "app.json", Path = configPath } },
            LogPaths = new[] { new CustomerPathEntry { Name = "app.log", Path = logPath } },
            Items = new[]
            {
                new CustomerModuleExecItemDefinition
                {
                    Id = "run",
                    Name = "前台运行",
                    Command = "nginx -g \"daemon off;\"",
                    Comment = "交互式前台运行，可进终端看实时输出",
                },
                new CustomerModuleExecItemDefinition
                {
                    Id = "reload",
                    Name = "重载配置",
                    Command = "nginx -s reload",
                    Comment = "一次性执行",
                },
                new CustomerModuleExecItemDefinition
                {
                    Id = "svc",
                    Name = "守护进程",
                    Command = "nginx",
                    Comment = "作为受管服务启动（PID 记录后可按树停止）",
                    IsService = true,
                },
            },
        };

        return new Workspace(module, dir);
    }

    // 定时任务页：预置任务表 + 一份日志，不启动调度循环。
    // 必须注入固定时钟：任务表的「下次执行」是 CronExpression 按**当前时刻**算出来的
    // （`*/30 * * * *` 每半小时一个刻度），用真实时间截出来的基线每 30 分钟就会漂一次——
    // 这是门禁的"非确定性"，只能在工具侧钉死，不能靠调阈值掩盖。
    private static (CronViewModel Vm, Window Window) BuildCronWindow(Workspace workspace, DateTimeOffset now)
    {
        var cronPath = Path.Combine(workspace.Dir, "cron-jobs.json");
        var cronLogDir = Path.Combine(workspace.Dir, "logs", "cron");
        Directory.CreateDirectory(cronLogDir);
        File.WriteAllText(cronPath, """
            {
              "version": 1,
              "tasks": [
                {
                  "id": "t1", "name": "每日备份站点", "command": "tar -czf backup.tgz www",
                  "schedule": "0 2 * * *", "enabled": true,
                  "lastRunAt": "2026-12-01T02:00:00+08:00", "lastExitCode": 0, "runCount": 12
                },
                {
                  "id": "t2", "name": "清理临时文件", "command": "rm -rf temp/*",
                  "schedule": "*/30 * * * *", "enabled": true,
                  "lastRunAt": "2026-12-01T01:30:00+08:00", "lastExitCode": 1,
                  "lastError": "执行失败：exit 1", "runCount": 41
                },
                {
                  "id": "t3", "name": "每周健康检查", "command": "php artisan health",
                  "schedule": "0 9 * * 1", "enabled": false, "runCount": 3
                }
              ]
            }
            """);
        File.WriteAllText(Path.Combine(cronLogDir, "t1.log"), """
            [2026-12-01 02:00:00] exit=0
            tar: removing leading '/' from member names
            backup.tgz written (18.4 MB)
            ----
            """);
        var cronService = new CronService(
            cronPath, cronLogDir, new StubExecutor(), new BackgroundTaskRegistry(), clock: () => now);
        cronService.Load();
        var cronVm = new CronViewModel(cronService, cronPath);
        var cronView = new CronView(cronVm);
        var cronWindow = ShowWindow(cronView, "FlyEnv.NET · 定时任务", 1100, 700);
        Pump(Task.CompletedTask);
        return (cronVm, cronWindow);
    }

    // 徽章族样本窗口：把"只有特定数据才出现"的徽章控件摆在一起（深浅各截一张）。
    // 为什么需要它：包列表的「已下载/已安装/来源」徽章要有本地包索引才有行，
    // 服务状态灯要运行态才有色；本地跑截图时这两处都是空的，偏色就永远照不到。
    private static Window BuildBadgeWindow()
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(16) };

        void Row(string caption, params Control[] items)
        {
            var captionText = new TextBlock { Text = caption, FontSize = 12 };
            captionText.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.TextSecondary"));
            panel.Children.Add(captionText);
            var line = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            foreach (var item in items)
                line.Children.Add(item);
            panel.Children.Add(line);
        }

        Row("包状态徽章（已下载 / 已安装 / 未下载=不渲染）",
            new PackageStateBadgeControl { State = PackageState.Downloaded },
            new PackageStateBadgeControl { State = PackageState.Installed },
            new PackageStateBadgeControl { State = null });

        Row("来源徽章",
            new SourceBadgeControl { SourceId = "builtin.one-env" },
            new SourceBadgeControl { SourceId = "local" });

        Row("服务状态灯（运行中 / 接管 / 启动中 / 停止中 / 崩溃 / 未知）",
            new ServiceStatusLightControl { State = ServiceRunState.Running },
            new ServiceStatusLightControl { State = ServiceRunState.Adopted },
            new ServiceStatusLightControl { State = ServiceRunState.Starting },
            new ServiceStatusLightControl { State = ServiceRunState.Stopping },
            new ServiceStatusLightControl { State = ServiceRunState.Crashed },
            new ServiceStatusLightControl { State = null });

        Row("分段页签（选中态：强调底色 + 白字）",
            new SegmentControl(new[] { "服务管理", "包管理", "配置" }));

        return ShowWindow(new Border { Child = panel }, "FlyEnv.NET · 徽章族", 620, 300);
    }

    // 提权形态样本：isSudo 执行项的徽章有三态（已提权 / 执行时弹 UAC / 平台不支持），
    // 其中「执行时弹 UAC」还会多出「以管理员身份重启」入口。这条路径此前在界面上**完全没有标记**
    // （勾了"需要管理员权限"也只能靠命令失败去猜），所以它必须进基线：配色靠
    // Brush.BadgeWarningBackground/Text 一对，改动即像素级可见。
    private static (CustomerModuleViewModel Vm, Window Window) BuildSudoWindow(
        Workspace workspace, ElevationStatus status, Func<DateTime> clock)
    {
        var module = new CustomerModuleDefinition
        {
            Id = "privileged",
            Label = "提权示例",
            ConfigPaths = workspace.Module.ConfigPaths,
            LogPaths = workspace.Module.LogPaths,
            Items = new[]
            {
                new CustomerModuleExecItemDefinition
                {
                    Id = "hosts",
                    Name = "改写 hosts",
                    Command = "cmd /c copy /y hosts.bak %SystemRoot%\\System32\\drivers\\etc\\hosts",
                    Comment = "写入系统目录，普通权限会直接被拒",
                    IsSudo = true,
                },
                new CustomerModuleExecItemDefinition
                {
                    Id = "svc",
                    Name = "注册服务",
                    Command = "sc create FlyEnvDemo binPath= \"C:\\FlyEnv\\demo.exe\"",
                    Comment = "作为受管服务注册（PID 记录后可按树停止）",
                    IsSudo = true,
                    IsService = true,
                },
                new CustomerModuleExecItemDefinition
                {
                    Id = "query",
                    Name = "查看状态",
                    Command = "sc query FlyEnvDemo",
                    Comment = "只读查询，不需要管理员",
                },
            },
        };

        var vm = new CustomerModuleViewModel(
            module,
            new CustomerModuleRuntime(new StubExecutor(), new StubElevationService(status)),
            new TerminalSessionFactory(new ReplayHost()),
            clock);
        var view = new CustomerModuleView(vm);
        var window = ShowWindow(view, "FlyEnv.NET · 自定义模块", 1000, 660);
        return (vm, window);
    }

    // 诊断页「运行权限」样本：这条信息此前只藏在自定义模块页的行内徽章里，而
    // "我到底是不是管理员"是全局问题，诊断页才是用户遇到权限异常时的第一站。
    // 单独造窗口而不用组合根的原因：组合根里的状态来自 WindowsPrincipal.IsInRole，
    // 换台机器（管理员/标准用户）截出的图就会不同——基线必须与运行环境无关。
    private static Window BuildDiagnosticsWindow(ElevationStatus status, IEventBus events)
    {
        var vm = new DiagnosticsViewModel(
            new[] { new ModuleFlag("nginx"), new ModuleFlag("mysql") },
            new NoRunningStates(),
            (flag, _) => Task.FromResult(new ServiceHealth { Flag = flag, Status = HealthStatus.Unknown }),
            (_, _) => Array.Empty<MetricsSample>(),
            () => status);
        var view = new DiagnosticsView(vm, events);
        var window = ShowWindow(view, "FlyEnv.NET · 诊断中心", 1000, 620);
        // 视图持有 30s 定时器与事件订阅：窗口关闭即释放，否则进程退出前还会再刷一轮。
        window.Closed += (_, _) => view.Dispose();
        return window;
    }

    private static Window ShowWindow(Control content, string title, int width, int height)    {
        var window = new Window
        {
            Title = title,
            Width = width,
            Height = height,
            Content = content,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    // 同步等待异步命令完成：一边跑 Dispatcher 队列（否则 ConfigureAwait(true) 的续体永远不执行），
    // 一边等任务结束。截图工具是单线程控制台，没有其它泵消息的地方。
    private static void Pump(Task task)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static string Capture(Window window, string path)
    {
        // 先把队列里的 UI 任务抽干（异步命令的续体、逐行输出回调都在这条队列上），
        // 再强制推进一次渲染时钟——headless 下布局/绘制挂在渲染定时器上，
        // 不 tick 就会截到"文本更新了但界面还没重排"的中间态（第一次跑正是这样少了几行）。
        DrainJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        DrainJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        using var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("渲染帧为空（headless 平台未启用真绘制？）");
        frame.Save(path, PngBitmapEncoderOptions.Default);
        return path;
    }

    // 反复抽干 Dispatcher 队列：Post 的回调可能在处理过程中再入队，单次 RunJobs 不一定清空。
    private static void DrainJobs()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }
    }

    private sealed record Workspace(CustomerModuleDefinition Module, string Dir);

    /// <summary>一张截图：名字 + 形态（决定基线文件名）+ 落盘路径。</summary>
    private sealed record Shot(string Name, string Variant, string Path)
    {
        /// <summary>基线文件名：浅色用裸名，其余带形态后缀。</summary>
        public string FileName => Variant == Light ? Name + ".png" : $"{Name}.{Variant}.png";
    }

    /// <summary>命令行选项。</summary>
    private sealed record Options(
        string OutDir, string BaselineDir, bool Update, bool Check, bool SelfTest, bool Sweep, bool Flow, bool Lines,
        bool Smoke, bool SmokeSelfTest)
    {
        public static Options Parse(string[] args)
        {
            var outDir = Path.Combine("out", "screenshots");
            string? baselineDir = null;
            var update = false;
            var check = false;
            var selfTest = false;
            var sweep = false;
            var flow = false;
            var lines = false;
            var smoke = false;
            var smokeSelfTest = false;

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--update":
                        update = true;
                        break;
                    case "--check":
                        check = true;
                        break;
                    case "--self-test":
                        selfTest = true;
                        break;
                    case "--sweep":
                        sweep = true;
                        break;
                    case "--flow":
                        flow = true;
                        break;
                    case "--lines":
                        lines = true;
                        break;
                    case "--smoke-self-test":
                        smokeSelfTest = true;
                        break;
                    case "--smoke":
                        // 只验证"每页都能渲染出内容"，不比对像素基线。
                        // 用途：CI runner 的字体/DPI 与开发机不同，像素级比对在 CI 上不可靠
                        // （首轮实测：本地 37/37 PASS，GitHub Windows runner 全红）。
                        // 把"能渲染"与"像素一致"拆成两道门禁：CI 守前者，后者留本地/人工评审。
                        smoke = true;
                        break;
                    case "--baseline":
                        if (i + 1 < args.Length)
                            baselineDir = args[++i];
                        break;
                    default:
                        if (!args[i].StartsWith("--", StringComparison.Ordinal))
                            outDir = args[i];
                        break;
                }
            }

            // 基线默认放仓库内（跟着源码走，clone 下来即可复用），而不是 out/ 产物目录。
            baselineDir ??= Path.Combine(FindRepositoryRoot(), "tools", "FlyEnv.Ui.Shots", "baseline");
            return new Options(outDir, baselineDir, update, check, selfTest, sweep, flow, lines, smoke, smokeSelfTest);
        }

        // 从运行目录向上找仓库根（含 FlyEnv.slnx）：不依赖当前工作目录，
        // 否则 `dotnet run` 与直接跑 exe 会指向两个不同的基线目录。
        private static string FindRepositoryRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "FlyEnv.slnx")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            return Directory.GetCurrentDirectory();
        }
    }

    // 运行态替身：真实协调器的**装饰器**——只改"某个模块是否在跑"这一个问答，其余全部转发。
    //
    // 为什么不是"自己实现一个空协调器"：DesktopComposition 会把同一个实例同时交给侧栏门面、
    // 外壳（一键启停/运行计数）和诊断页。若换成一个不通真实设备的空实现，这些消费方读到的
    // 就是另一套事实，截出来的图与线上不同构——正是本工具早期"少注依赖导致按钮消失"那类错误的翻版。
    //
    // 为什么运行态必须由替身给：本工具不能起真实进程（会在评审机/CI 上跑），
    // 而没有服务在跑时，两种"运行中"标记根本不会被绘制，这部分界面就永远没有像素证据。
    private sealed class RunningStateOverride : ILifecycleCoordinator
    {
        private readonly ILifecycleCoordinator _inner;
        private readonly ModuleFlag _flag;

        // 被伪装的运行态条目（null=不伪装，一切按真实协调器回答）。
        private volatile ServiceRuntimeEntry? _entry;

        public RunningStateOverride(ILifecycleCoordinator inner, ModuleFlag flag)
        {
            _inner = inner;
            _flag = flag;
        }

        // 只允许在截图过程中"拨动开关"，不影响真实协调器的登记表。
        public void Set(ServiceRuntimeEntry? entry) => _entry = entry;

        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag)
            => flag == _flag && _entry is { } entry ? entry : _inner.GetRuntimeState(flag);

        public IReadOnlyList<ServiceRuntimeEntry> RunningServices()
        {
            var real = _inner.RunningServices();
            if (_entry is not { } entry)
                return real;
            // 合并而不是替换：万一评审机上真有服务在跑，列表里不能凭空少掉它们。
            return real.Where(e => e.Flag != _flag).Append(entry).ToArray();
        }

        public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
            => _inner.StartAsync(flag, version, source, ct);

        public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => _inner.StopAsync(flag, source, ct);

        public Task<OperationResult> RestartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
            => _inner.RestartAsync(flag, version, source, ct);

        public Task<OperationResult> SwitchVersionAsync(ModuleFlag flag, string newVersion, OperationSource source, CancellationToken ct)
            => _inner.SwitchVersionAsync(flag, newVersion, source, ct);

        public Task<OperationResult> PauseAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => _inner.PauseAsync(flag, source, ct);

        public Task<OperationResult> ResumeAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
            => _inner.ResumeAsync(flag, source, ct);

        public bool IsBusy(ModuleFlag flag) => _inner.IsBusy(flag);

        public IReadOnlyList<OperationSnapshot> ActiveOperations() => _inner.ActiveOperations();

        public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct)
            => _inner.MarkCrashedAsync(flag, ct);

        public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct)
            => _inner.ReconcileAsync(ct);
    }

    // 空执行器：截图只验布局，不需要真的跑命令（也避免工具在评审机上碰外部程序）。
    private sealed class StubExecutor : ICommandExecutor
    {
        public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new CommandResult());

        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(1);

        public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;

        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();

        public bool IsProcessAlive(int pid) => false;

        public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.CompletedTask;
    }

    // 诊断页替身：没有任何运行中的服务。刻意不用真实运行态——
    // 有数据就会有真实采样时间，曲线 X 轴随墙钟漂移，像素基线立刻变成随机红。
    private sealed class NoRunningStates : IRuntimeStateLookup
    {
        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) => null;
    }

    // 提权替身：只回报状态，绝不真提权——截图工具可能在评审机/CI 上跑，
    // 一次多余的 UAC 弹窗就足以让门禁卡死等人工点击。TryRestartElevated 恒 false 同理。
    private sealed class StubElevationService : IElevationService
    {
        public StubElevationService(ElevationStatus status) => Status = status;

        public ElevationStatus Status { get; }

        public Task<ElevatedRunResult> RunElevatedAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new ElevatedRunResult { Outcome = new CommandResult() });

        public Task<ElevatedRunResult> SpawnElevatedAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new ElevatedRunResult { Outcome = new CommandResult(), Pid = 4242 });

        public bool TryRestartElevated() => false;
    }

    // 回放宿主：不启动真实进程，只按剧本回吐几行输出，让终端的"边跑边显示"形态可见。
    // 输出走 Post（而不是当场回调）：真实进程的输出一定晚于"启动成功"，这样截图里的顺序才与线上一致。
    private sealed class ReplayHost : IInteractiveProcessHost
    {
        public IInteractiveProcess Start(CommandRequest request, Action<string> onOutput, Action<int> onExit)
        {
            foreach (var line in new[]
                     {
                         "[info] nginx: configuration file test is successful",
                         "[info] nginx: master process started (pid 4242)",
                         "[info] listening on 0.0.0.0:8080",
                         "[info] worker process 4243 started",
                     })
            {
                var captured = line;
                Dispatcher.UIThread.Post(() => onOutput(captured));
            }
            return new ReplayProcess();
        }
    }

    private sealed class ReplayProcess : IInteractiveProcess
    {
        public int Pid => 4242;

        public bool IsRunning => true;

        public void WriteLine(string text) { }

        public Task KillAsync(CancellationToken ct) => Task.CompletedTask;

        public void Dispose() { }
    }
}
