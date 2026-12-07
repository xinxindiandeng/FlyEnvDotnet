using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.Controls;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Shell;

/// <summary>
/// 主外壳容器（Shell 层）：四区域布局（标题栏 / 侧边栏 / 内容 / 状态栏）。
/// 布局在 MainShell.axaml（标签语言）；本类只做依赖注入与区域填充，不感知页面类型。
/// 内容切换由 <see cref="INavigationService"/> 驱动 <see cref="ContentRegion"/>；
/// 导航变化时顺带把当前页标题写进标题栏（省掉"标题栏不知道自己在哪一页"的割裂感）。
/// </summary>
public partial class MainShell : UserControl, IDisposable
{
    private readonly TitleBarRegion? _titleBar;
    private readonly SidebarRegion? _sidebar;
    private readonly INavigationService? _nav;

    private bool _expanded = true;
    private const double ExpandedWidth = 268;
    private const double FoldedWidth = 64;

    /// <summary>内容区域（导航服务挂载页面）。</summary>
    public ContentRegion ContentRegion { get; }

    /// <summary>折叠/展开侧边栏（268 ↔ 64px）。</summary>
    public void ToggleSidebar()
    {
        _expanded = !_expanded;
        if (_sidebar is not null)
            _sidebar.Width = _expanded ? ExpandedWidth : FoldedWidth;
        _sidebar?.SetExpanded(_expanded);
    }

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public MainShell()
    {
        InitializeComponent();
        ContentRegion = new ContentRegion();
    }

    /// <summary>构造主外壳。</summary>
    /// <param name="registry">页面注册表（侧边栏菜单数据源）。</param>
    /// <param name="nav">导航服务（已创建，装配后由窗口 Attach 内容容器）。</param>
    /// <param name="shell">外壳 VM（顶栏命令/状态栏）。</param>
    /// <param name="vm">主 VM（模块分组数据）。</param>
    /// <param name="window">宿主窗口（标题栏窗口控制）。</param>
    public MainShell(IPageRegistry registry, INavigationService nav, ShellViewModel shell, MainViewModel vm, Window window)
    {
        InitializeComponent();
        _nav = nav;

        _titleBar = new TitleBarRegion(window, UiStrings.WindowTitle);
        _sidebar = new SidebarRegion(registry, nav, shell, vm) { Width = ExpandedWidth };
        ContentRegion = new ContentRegion();

        var titleBarHost = this.FindControl<ContentControl>("TitleBarHost")!;
        var sidebarHost = this.FindControl<ContentControl>("SidebarHost")!;
        var contentHost = this.FindControl<ContentControl>("ContentHost")!;
        var notificationHost = this.FindControl<ContentControl>("NotificationHost")!;
        var statusBarHost = this.FindControl<ContentControl>("StatusBarHost")!;

        titleBarHost.Content = _titleBar;
        sidebarHost.Content = _sidebar;
        contentHost.Content = ContentRegion;
        notificationHost.Content = new NotificationBannerControl(shell);
        // 隐藏时 IsVisible=false：既不占布局空间，也不拦截内容区的点击。
        notificationHost.Bind(Visual.IsVisibleProperty,
            new Binding(nameof(ShellViewModel.HasNotification)) { Source = shell });
        statusBarHost.Content = new StatusBarRegion(shell);

        nav.CurrentChanged += OnCurrentChanged;
        OnCurrentChanged(nav.Current);
    }

    /// <summary>释放区域资源与导航订阅。</summary>
    public void Dispose()
    {
        if (_nav is not null)
            _nav.CurrentChanged -= OnCurrentChanged;
        _titleBar?.Dispose();
        _sidebar?.Dispose();
    }

    private void OnCurrentChanged(IPageComponent? current) => _titleBar?.SetPageTitle(current?.Title);

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
