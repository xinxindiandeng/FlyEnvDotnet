using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using FlyEnv.Ui.Composition;

namespace FlyEnv.Ui;

/// <summary>
/// Avalonia 应用（X4 / P8）。样式经 App.axaml（Fluent 主题 + 全局样式 + 语义色资源）；
/// 主窗口依赖由组合根（H1）打包为 <see cref="ShellContext"/> 一次注入。本类不直接耦合业务。
/// 主题切换：UiTheme.SetDark → 本类同步刷新 App.Resources 画刷（DynamicResource 自动跟随）。
/// </summary>
public partial class App : Avalonia.Application
{
    /// <summary>组合根快照（VM / 外壳 / 页面注册表及全局页依赖）。</summary>
    public ShellContext? Context { get; set; }

    /// <inheritdoc />
    public override void Initialize()
    {
        // 决策：Fluent 主题 + 全局样式/语义色资源经 App.axaml（标签语言）；
        // 颜色经资源画刷（DynamicResource），主题切换由 ApplyThemeResources 同步刷新。
        AvaloniaXamlLoader.Load(this); // 标签语言：从 App.axaml 加载 Styles/资源（运行时加载，不依赖生成器）
        UiTheme.Changed += ApplyThemeResources;
        ApplyThemeResources();
    }

    // 主题切换 → 同步 App.Resources 语义色画刷（XAML DynamicResource 引用自动跟随）。
    private void ApplyThemeResources()
    {
        SetBrush("Brush.WindowBackground", UiTheme.Background);
        SetBrush("Brush.SidebarBackground", UiTheme.SidebarBackground);
        SetBrush("Brush.Surface", UiTheme.Surface);
        SetBrush("Brush.SurfaceAlt", UiTheme.SurfaceAlt);
        SetBrush("Brush.TextPrimary", UiTheme.TextPrimary);
        SetBrush("Brush.TextSecondary", UiTheme.TextSecondary);
        SetBrush("Brush.TextTertiary", UiTheme.TextTertiary);
        SetBrush("Brush.Accent", UiTheme.Accent);
        SetBrush("Brush.AccentSoft", UiTheme.AccentSoft);
        SetBrush("Brush.OnAccent", UiTheme.OnAccent);
        SetBrush("Brush.Border", UiTheme.Border);
        SetBrush("Brush.BorderStrong", UiTheme.BorderStrong);
        SetBrush("Brush.HoverBackground", UiTheme.HoverBackground);
        SetBrush("Brush.SelectedBackground", UiTheme.SelectedBackground);
        SetBrush("Brush.Success", UiTheme.Success);
        SetBrush("Brush.Danger", UiTheme.Danger);
        SetBrush("Brush.DangerSoft", UiTheme.DangerSoft);
        SetBrush("Brush.Warning", UiTheme.Warning);
        SetBrush("Brush.Info", UiTheme.Info);
        SetBrush("Brush.GlassSurface", UiTheme.GlassSurface);
        SetBrush("Brush.GlassBorder", UiTheme.GlassBorder);
        SetBrush("Brush.BadgeText", UiTheme.BadgeText);
        // 徽章成对色（底 + 字）：控件必须成对引用，不能拿语义色当底再压白字（FLY1502）。
        SetBrush("Brush.BadgeSuccessBackground", UiTheme.BadgeSuccessBackground);
        SetBrush("Brush.BadgeSuccessText", UiTheme.BadgeSuccessText);
        SetBrush("Brush.BadgeInfoBackground", UiTheme.BadgeInfoBackground);
        SetBrush("Brush.BadgeInfoText", UiTheme.BadgeInfoText);
        SetBrush("Brush.BadgeWarningBackground", UiTheme.BadgeWarningBackground);
        SetBrush("Brush.BadgeWarningText", UiTheme.BadgeWarningText);
        SetBrush("Brush.BadgeNeutralBackground", UiTheme.BadgeNeutralBackground);
        SetBrush("Brush.BadgeNeutralText", UiTheme.BadgeNeutralText);
        // Fluent 占位文字：与三级文字同源，深色下不会比正文更显眼。
        SetBrush("TextControlPlaceholderForeground", UiTheme.TextTertiary);

        // Fluent 滚动条：默认是中性灰（浅 #7A7A7A / 深 #858585），既不在本主题色板里，
        // 也与"文字三级阶梯"无关——侧边栏那条 1px 细线因此读作"系统的灰边"而不是"我们的滚动条"。
        //
        // ⚠ 键名不是猜的：取自 Avalonia 11.2.0 `Avalonia.Themes.Fluent/Controls/ScrollBar.xaml`
        // 的模板本身。Thumb 的**默认**背景由 ControlTheme `FluentScrollBarThumb` 的 Setter 给出，
        // 用的是 `ScrollBarPanningThumbBackground`（"panning"），**不是** `ScrollBarThumbBackground`
        // ——上一轮就是照直觉填了后者，改完像素一模一样，才整组撤掉（见 UI 改版方案 §11.7）。
        // 展开态（IsExpanded=true，指针进入/拖动）由 ScrollBar 的样式另设 `ScrollBarThumbBackgroundColor`。
        //
        // 配色复用既有阶梯而不是新增色系：静止=三级文字（装饰性、非关键语义），
        // 悬停=二级文字，按下与展开同为二级文字（反馈靠"展开成整条"表达，不靠再压深）。
        //
        // ⚠ 两条路径都要有值，缺一条就有一种情况是错的：
        //   · 首帧/浅色 → 走 App.axaml 里同名的默认画刷（标签语言先解析一遍）；
        //   · 深色与主题切换 → 走这里。实测：只留 XAML 默认值时，浅色是 #8A919C 而深色仍是它（不跟随），
        //     所以 ThemeTokenTests 同时守"XAML 默认值与 Theme.cs 一致"和"键名存在"。
        SetBrush("ScrollBarPanningThumbBackground", UiTheme.TextTertiary);
        SetBrush("ScrollBarThumbFillPointerOver", UiTheme.TextSecondary);
        SetBrush("ScrollBarThumbFillPressed", UiTheme.TextSecondary);
        SetBrush("ScrollBarThumbBackgroundColor", UiTheme.TextSecondary);
        // 禁用态（内容不可滚）压到边框色：比三级文字更弱，不会让人以为能拖。
        SetBrush("ScrollBarThumbFillDisabled", UiTheme.BorderStrong);
        // 轨道只在展开态显形（模板里 TrackRect 的 Opacity 由 0 → 1），故与边框同源。
        SetBrush("ScrollBarTrackFill", UiTheme.Border);
        SetBrush("ScrollBarTrackFillPointerOver", UiTheme.BorderStrong);
        SetColor("ScrollBarTrackStroke", Colors.Transparent);
        // 展开态轨道底（整条 10px 的槽）：比侧边栏亮一档，读作"凹进去的槽"而不是"多了一条竖带"。
        SetBrush("ScrollBarBackgroundPointerOver", UiTheme.SurfaceAlt);
    }

    private void SetBrush(string key, IBrush brush)
    {
        var color = brush is ISolidColorBrush scb ? scb.Color : Colors.Transparent;
        Resources[key] = new ImmutableSolidColorBrush(color);
    }

    // 直接写色值的重载：仅用于"主题里没有对应语义色、必须是透明"的个别键
    // （如滚动条轨道描边——留着 Fluent 的默认描边会在展开态多出一圈硬边）。
    private void SetColor(string key, Color color) => Resources[key] = new ImmutableSolidColorBrush(color);

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        // UI 线程异常兜底（非功能设计 §1：不崩主窗口；Avalonia UnhandledException 标记已处理）。
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            System.Console.Error.WriteLine($"[ui] unhandled: {e.Exception}");
            e.Handled = true;
        };

        // 框架初始化后构造主窗口（依赖由组合根一次注入）。
        if (ApplicationLifetime is ClassicDesktopStyleApplicationLifetime desktop)
        {
            var ctx = Context ?? throw new InvalidOperationException(
                string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.DiNotInjected, nameof(ShellContext)));

            // 代码字体（设置 codeFont/codeFontSize）：启动即应用；未设置用内置等宽默认。
            CodeFontManager.Apply(ctx.Launch.CodeFont, ctx.Launch.CodeFontSize);

            var window = new MainWindow(ctx.Vm, ctx.Shell, ctx.PageRegistry,
                ctx.Launch.CloseToTray, () => desktop.Shutdown());

            // 退出语义显式化：窗口关闭≠进程退出（关闭即托盘 / 托盘常驻），
            // 只有 MainWindow 走完停服流程后调用 Shutdown() 才结束进程。
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => window.Dispose();

            // 启动隐藏（demo Setup/AutoHide）：不挂 MainWindow——生命周期不再自动 Show，
            // 避免"先显示再隐藏"的窗口闪现；托盘「显示主界面」仍可 Show 出来。
            if (!ctx.Launch.AutoHide)
                desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
