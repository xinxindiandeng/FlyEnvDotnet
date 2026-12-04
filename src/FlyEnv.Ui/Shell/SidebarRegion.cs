using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Shell;

/// <summary>
/// 侧边栏区域（Shell 层 / 声明式）：
/// 数据由 <see cref="SidebarViewModel"/> 提供（模块分组 + 全局页拍平成单列行），
/// 本类只负责三件事：构造 VM、把导航变化回灌给 VM、折叠时同步展开态。
///
/// 相对 v1 的变化：原实现用 <c>new</c> 逐个拼控件（分组 Border / ModuleItemControl / GlobalButton）
/// 并手动订阅主题与悬停，属于命令式 UI；v2 全部改为 XAML 模板 + 绑定，本类不再感知行的外观。
/// </summary>
public partial class SidebarRegion : UserControl, IDisposable
{
    private readonly INavigationService? _nav;
    private readonly SidebarViewModel? _vm;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public SidebarRegion() => InitializeComponent();

    /// <summary>构造侧边栏区域。</summary>
    /// <param name="registry">页面注册表（全局页菜单数据源）。</param>
    /// <param name="nav">导航服务（点击行 → 导航；导航变化 → 激活态回灌）。</param>
    /// <param name="shell">外壳 VM（工具条命令）。</param>
    /// <param name="vm">主 VM（模块分组数据源）。</param>
    public SidebarRegion(IPageRegistry registry, INavigationService nav, ShellViewModel shell, MainViewModel vm)
    {
        InitializeComponent();
        _nav = nav;
        _vm = new SidebarViewModel(vm, shell, registry.ByGroup("global"), id => nav.Navigate(id));
        DataContext = _vm;

        nav.CurrentChanged += OnCurrentChanged;
        OnCurrentChanged(nav.Current);
    }

    /// <summary>展开/折叠（折叠 = 只留图标列；搜索框与分组标题随 VM 隐藏）。</summary>
    /// <param name="expanded">true=展开。</param>
    public void SetExpanded(bool expanded)
    {
        if (_vm is not null)
            _vm.IsExpanded = expanded;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_nav is not null)
            _nav.CurrentChanged -= OnCurrentChanged;
        _vm?.Dispose();
    }

    private void OnCurrentChanged(IPageComponent? current) => _vm?.SetActive(current?.Id);

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
