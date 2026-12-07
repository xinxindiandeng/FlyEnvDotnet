using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FlyEnv.Application.Events;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Ui.Controls;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 模块主视图（P8 界面 02 / 布局对齐 demo 模块 Index.vue）：
/// 分段页签（服务管理 / 包管理 / 配置 / 日志）+ 扩展位注入独特页签。
/// 只认 <see cref="ModuleDescriptor"/>（Flag/Category）装配，禁止 if-flag 硬编码分支；
/// 服务/配置/日志共享同一 <see cref="ServiceManagementViewModel"/>（能力拆分，订阅单点）。
/// <para>
/// **未安装只留「服务管理 / 包管理」**：配置、日志、扩展页签（站点/扩展/PHP 扩展/phpMyAdmin）
/// 管的对象（安装目录里的 conf/ini/log）此时根本不存在，摆出来只会让人点进一片空白。
/// 装好之后（PackageEvent=installed）实时补上，不必离开当前页。
/// </para>
/// </summary>
public partial class ModuleView : UserControl, IDisposable
{
    private readonly ServiceManagementView _serviceView = null!;
    private IDisposable? _tabTheme;
    private readonly IDisposable _installWatch = null!;
    private readonly ModuleDescriptor _descriptor = null!;
    private readonly string _modulesDir = string.Empty;
    private readonly List<TabEntry> _tabs = new();
    private List<TabEntry> _visible = new();
    private bool _installed;

    /// <summary>设计器预览用（运行时请用带参构造）。</summary>
    public ModuleView() => InitializeComponent();

    /// <summary>构造模块主视图。</summary>
    /// <param name="descriptor">当前模块描述符。</param>
    /// <param name="manager">软件包管理器。</param>
    /// <param name="platform">平台信息。</param>
    /// <param name="runtime">模块运行态门面（组合根统一注入；服务页启停/状态灯共用）。</param>
    /// <param name="events">事件总线（服务页状态灯订阅 + 安装完成补页签）。</param>
    /// <param name="store">包索引存储。</param>
    /// <param name="logsDir">日志目录。</param>
    /// <param name="downloadsDir">本地包目录（包管理导入/本地源）。</param>
    /// <param name="extensionTabs">已按 Category/Flag 匹配的扩展页签（ModulePage 过滤；空=仅通用页签）。</param>
    /// <param name="modulesDir">模块安装目录（判断"本地有没有装"，空=宿主未提供，按已安装处理）。</param>
    public ModuleView(
        ModuleDescriptor descriptor,
        PackageManager manager,
        IPlatformInfo platform,
        ModuleRuntimeStore runtime,
        IEventBus events,
        IPackageStore store,
        string logsDir,
        string downloadsDir,
        IReadOnlyList<TabSpec>? extensionTabs = null,
        string modulesDir = "")
    {
        InitializeComponent();
        _descriptor = descriptor;
        _modulesDir = modulesDir;
        _installed = ModuleInstallProbe.IsInstalled(modulesDir, descriptor.Flag);

        // 服务/配置/日志共享同一 VM（能力拆分，EventBus 订阅仅服务视图一处）。
        // 卸载接缝：走 PackageManager（删解压目录 + 移索引 + 广播 uninstalled），
        // 只删托管目录——旧实现只删索引，磁盘和页签都还当它装着。
        var serviceVm = new ServiceManagementViewModel(runtime, store, descriptor.Flag, logsDir,
            (version, ct) => manager.UninstallAsync(PackageManager.BuildIdentity(descriptor.Flag, version, platform), ct));
        _serviceView = new ServiceManagementView(serviceVm, events);

        // 页签登记：内置三页（配置/日志）与扩展页签都要求"本地已装"。
        _tabs.Add(new TabEntry { Header = UiStrings.TabService, Page = WrapCard(_serviceView) });
        _tabs.Add(new TabEntry
        {
            Header = UiStrings.TabPackages,
            Page = WrapCard(new PackageManagementView(new PackageManagerViewModel(manager, platform, descriptor.Flag, downloadsDir,
                // 不受信来源安装前弹确认（P0 无 OS 沙箱；未挂载到窗口时保守放行避免拦截失败）。
                async sourceId =>
                {
                    var owner = TopLevel.GetTopLevel(this) as Window;
                    if (owner is null) return true;
                    return MessageDialog.Confirm(owner,
                        string.Format(CultureInfo.CurrentCulture, UiStrings.ConfirmUntrusted, sourceId),
                        UiStrings.ConfirmUntrustedTitle, yesText: UiStrings.BtnInstall);
                }))),
        });
        _tabs.Add(new TabEntry { Header = UiStrings.TabConfig, Page = WrapCard(new ConfigView(serviceVm)), RequiresInstall = true });
        _tabs.Add(new TabEntry { Header = UiStrings.TabErrorLog, Page = WrapCard(new LogsView(serviceVm, "error")), RequiresInstall = true });
        _tabs.Add(new TabEntry { Header = UiStrings.TabAccessLog, Page = WrapCard(new LogsView(serviceVm, "access")), RequiresInstall = true });

        // 扩展位：ModulePage 已按 Category/Flag 过滤，本层直接注入并惰性创建（首次选中才实例化，FUNC-07）。
        if (extensionTabs is not null)
        {
            foreach (var spec in extensionTabs)
                _tabs.Add(new TabEntry { Header = spec.Header, Spec = spec, RequiresInstall = true });
        }

        BuildTabs();

        // 装好/卸载后页签集合要跟着变（否则用户装完还得切页才算"刷新"）。
        // 事件总线是异步派发的，所以这里再 marshal 回 UI 线程重建控件。
        _installWatch = events.Subscribe<PackageEvent>((e, _) =>
        {
            // 装完/卸载后页签集合都要跟着变：只处理 installed 的话，卸载后配置/日志页签会赖着不走。
            if (string.Equals(e.Kind, PackageEventKinds.Installed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.Kind, PackageEventKinds.Uninstalled, StringComparison.OrdinalIgnoreCase))
                Dispatcher.UIThread.Post(RefreshInstallState);
            return Task.CompletedTask;
        });
    }

    private ContentControl SegmentHost = null!;
    private ContentControl ContentHost = null!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        SegmentHost = this.FindControl<ContentControl>("SegmentHost")!;
        ContentHost = this.FindControl<ContentControl>("ContentHost")!;
    }

    /// <summary>释放服务页事件订阅 + 扩展组件（页面切走时调用，防泄漏）。</summary>
    public void Dispose()
    {
        _installWatch?.Dispose();
        _serviceView.Dispose();
        _tabTheme?.Dispose();
        foreach (var c in _cards)
            c.Dispose();
        _cards.Clear();
        foreach (var entry in _tabs)
            entry.Component?.Dispose();
        _tabs.Clear();
        _visible.Clear();
    }

    /// <summary>导航到服务管理页（定位入口回调；日志尾部加载在 LogsView 构造已自动执行）。</summary>
    public void NavigateToServiceLogs()
    {
        // 服务页签即默认页签；定位日志尾部由 LogsView 构造自动加载（P4 结转 #6 语义保留）。
    }

    // 按「是否已安装」重建页签条。首次构造与安装状态翻转都走这里，保证两条路径完全一致。
    private void BuildTabs()
    {
        _visible = _tabs.Where(t => !t.RequiresInstall || _installed).ToList();

        var segment = new SegmentControl(_visible.Select(t => t.Header).ToList());
        segment.SelectionChanged += index => ContentHost.Content = Activate(index);

        _tabTheme?.Dispose(); // 旧页签条的主题订阅要还回去，否则每次重建漏一个
        _tabTheme = segment;
        SegmentHost.Content = segment;
        ContentHost.Content = Activate(0);
    }

    // 安装状态变了才重建（事件每次安装都会来，无变化时重建会白闪一下）。
    private void RefreshInstallState()
    {
        var installed = ModuleInstallProbe.IsInstalled(_modulesDir, _descriptor.Flag);
        if (installed == _installed)
            return;
        _installed = installed;
        BuildTabs();
    }

    // 激活页签：扩展页签首次选中时惰性创建组件（FUNC-07：按需创建 + 缓存释放）。
    private Control Activate(int index)
    {
        if (_visible.Count == 0)
            return new TextBlock { Text = string.Empty };
        if (index < 0 || index >= _visible.Count)
            index = 0;

        var entry = _visible[index];
        if (entry.Page is null && entry.Spec is not null)
        {
            try
            {
                var created = entry.Spec.ContentFactory?.Invoke();
                var component = created as IPageComponent;
                entry.Component = component;
                entry.Page = component?.View ?? created as Control;
            }
            catch (Exception)
            {
                // 扩展组件构造失败：保留空卡片（不崩模块页）。已创建的组件会被缓存，
                // 失败则不缓存——下次点还能重试。
            }
        }

        // 内置页在登记时就已经包好卡片（构造里的 WrapCard(...)），这里**不能再包一层**：
        // 多一层 PageCardControl 就是多一层内边距/描边，内容整体内缩若干像素——
        // 逻辑单测看不出来，像素门禁会立刻报红（本文件改动后实测 main-window-module 3 张全红）。
        // 只有惰性创建的扩展页需要在这里补卡片。
        if (entry.Page is PageCardControl ready)
            return ready;

        entry.Card ??= WrapCard();
        if (entry.Page is not null)
            entry.Card.Child = entry.Page;
        return entry.Card;
    }

    // 页面包卡片（对齐 demo main-block）；登记以便释放。
    private readonly List<PageCardControl> _cards = new();

    private PageCardControl WrapCard(Control? view = null)
    {
        var card = new PageCardControl();
        if (view is not null)
            card.Child = view;
        _cards.Add(card);
        return card;
    }

    // 页签条目：内置页（Page 已建）/ 扩展页（Spec 惰性）/ 是否要求"本地已装"。
    private sealed class TabEntry
    {
        public required string Header { get; init; }
        public Control? Page { get; set; }
        public TabSpec? Spec { get; init; }
        public IPageComponent? Component { get; set; }
        public PageCardControl? Card { get; set; }
        public bool RequiresInstall { get; init; }
    }
}
