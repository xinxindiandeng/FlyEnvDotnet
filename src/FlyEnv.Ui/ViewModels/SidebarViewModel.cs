using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Ui.Navigation;

namespace FlyEnv.Ui.ViewModels;

/// <summary>侧边栏行类型（扁平列表：分组头与菜单项共用一个虚拟化列表）。</summary>
public enum SidebarRowKind
{
    /// <summary>分组标题（不可点击，仅分隔）。</summary>
    GroupHeader,

    /// <summary>模块项（点击 = 选中模块 + 导航）。</summary>
    Module,

    /// <summary>全局页项（服务总览/设置/诊断…）。</summary>
    Global,
}

/// <summary>
/// 侧边栏行（扁平化后的单个可视行）。
/// 为什么扁平：71 个模块 + 分组头若用嵌套 ItemsControl，滚动区无法虚拟化，
/// 首屏要实例化全部 71 行（含启停开关绑定），而嵌套 ListBox 又要处理"多个选中源"。
/// 扁平成一个 ListBox 后：单选中源、行回收、滚动位置稳定。
///
/// 行自身不持有"我是否被选中"的独立状态（那会和 <see cref="ModuleItem.IsSelected"/> 打架）：
/// 模块行转发模块的 IsSelected，全局行用导航注入的 <see cref="IsActive"/>。
/// </summary>
public sealed partial class SidebarRow : ObservableObject
{
    private SidebarRow(SidebarRowKind kind, string title)
    {
        Kind = kind;
        Title = title;
    }

    /// <summary>行类型。</summary>
    public SidebarRowKind Kind { get; }

    /// <summary>显示标题（分组名 / 模块名 / 全局页名）。</summary>
    public string Title { get; }

    /// <summary>字形键（全局页专用；模块行为 null，模板改画 <see cref="Monogram"/>）。</summary>
    public string? GlyphKey { get; private init; }

    /// <summary>模块标记（1–2 字符；全局页为 null）。</summary>
    public string? Monogram { get; private init; }

    /// <summary>是否有矢量字形（模板据此二选一，不用转换器）。</summary>
    public bool HasGlyph => !string.IsNullOrEmpty(GlyphKey);

    /// <summary>是否有文字标记。</summary>
    public bool HasMonogram => !string.IsNullOrEmpty(Monogram);

    /// <summary>模块项（Kind=Module 时非空；选中态与运行态由它自身通知）。</summary>
    public ModuleItem? Module { get; private init; }

    /// <summary>页面 Id（Kind=Global 时非空）。</summary>
    public string? PageId { get; private init; }

    /// <summary>是否分组标题（模板据此只画标题，不画图标行）。</summary>
    public bool IsHeader => Kind == SidebarRowKind.GroupHeader;

    /// <summary>是否可点击（分组头不可）。</summary>
    public bool IsNavigable => Kind != SidebarRowKind.GroupHeader;

    /// <summary>
    /// 是否当前激活。**唯一事实源是导航的当前页 Id**（见 <see cref="SidebarViewModel.SetActive"/>）——
    /// 模块行不再转发 <see cref="ModuleItem.IsSelected"/>。
    /// <para>
    /// 为什么改：ModuleItem.IsSelected 表示"模块页当前展示的是它"，离开模块页去设置页时**仍然为真**
    /// （MainViewModel 构造时还会默认选中第一个模块）。于是侧边栏出现两行同时带激活条
    /// （折叠态截图实测：y=275 是"启动组"、y=569 是上次停留的模块 GI）。
    /// 视觉上的"我在哪"只能有一个答案，故选导航 Id 作单一来源。
    /// </para>
    /// </summary>
    public bool IsRowActive => IsActive;


    /// <summary>模块是否正在运行。</summary>
    public bool IsRunning => Module?.Runtime is not null;

    /// <summary>
    /// 展开态的行尾状态点（参与布局：占 Auto 列，靠右）。
    /// 折叠态不用它——见 <see cref="ShowRunDotFolded"/>。
    /// </summary>
    public bool ShowRunDot => IsRunning && IsExpanded;

    /// <summary>
    /// 折叠态的状态点：叠在图标底块的右上角，**不参与布局**。
    /// <para>
    /// 为什么必须叠：折叠时行宽只有 48px（64 − 列表左右各 8），底块 24 + 状态点 14 + 内边距 14 = 52，
    /// 超出可用宽度；而 row-body 是居中对齐的，超出部分会向两侧各溢 2px，把图标挤得看起来偏右。
    /// 叠在底块内部后，有没有在运行都不会改变图标的水平位置。
    /// </para>
    /// </summary>
    public bool ShowRunDotFolded => IsRunning && !IsExpanded;


    /// <summary>是否展开（模板据此收起文字与开关；由 VM 在重建时同步）。</summary>
    [ObservableProperty]
    private bool _isExpanded = true;

    /// <summary>是否分组前第一行（画一条分隔线，替代"底部独立滚动区"）。</summary>
    [ObservableProperty]
    private bool _isGroupFirst;

    /// <summary>全局行的激活态（模块行不使用，见 <see cref="IsRowActive"/>）。</summary>
    [ObservableProperty]
    private bool _isActive;

    /// <summary>构造分组标题行。</summary>
    /// <param name="title">分组名。</param>
    public static SidebarRow Header(string title) => new(SidebarRowKind.GroupHeader, title);

    /// <summary>构造模块行（订阅模块的选中态变化，转发给 <see cref="IsRowActive"/>）。</summary>
    /// <param name="item">模块项。</param>
    public static SidebarRow ForModule(ModuleItem item)
    {
        var row = new SidebarRow(SidebarRowKind.Module, item.DisplayName)
        {
            Module = item,
            Monogram = item.Monogram,
        };
        item.PropertyChanged += row.OnModulePropertyChanged;
        return row;
    }

    /// <summary>构造全局页行。</summary>
    /// <param name="page">注册表条目。</param>
    public static SidebarRow ForGlobal(PageDescriptor page)
        => new(SidebarRowKind.Global, page.Title) { PageId = page.Id, GlyphKey = page.Icon };

    /// <summary>退订模块事件（行被重建/释放时调用，防泄漏）。</summary>
    public void Detach()
    {
        if (Module is { } item)
            item.PropertyChanged -= OnModulePropertyChanged;
    }

    private void OnModulePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 不订阅 IsSelected：激活态已改由导航 Id 单一驱动（见 IsRowActive 的说明）。
        if (e.PropertyName is nameof(ModuleItem.Runtime))
        {
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(ShowRunDot));
            OnPropertyChanged(nameof(ShowRunDotFolded));
        }
        else if (e.PropertyName is nameof(ModuleItem.IsSidebarVisible))
        {
            OnPropertyChanged(nameof(IsNavigable));
        }
    }

    partial void OnIsActiveChanged(bool value) => OnPropertyChanged(nameof(IsRowActive));

    // 折叠/展开切换时状态点的呈现方式随之改变（行尾 ↔ 底块角上）。
    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowRunDot));
        OnPropertyChanged(nameof(ShowRunDotFolded));
    }
}

/// <summary>
/// 侧边栏视图模型（Shell 层 MVVM）：
/// 把 <see cref="MainViewModel.Groups"/>（模块分组）与注册表全局页拍平成一维行列表，
/// 负责搜索过滤、激活态、折叠态与点击导航。
///
/// 依赖方向：本类不引用 <c>INavigationService</c>（它带 Avalonia Control），
/// 只持有 <c>Func&lt;string, void&gt;</c> 导航回调 —— 无 Avalonia 依赖，可在无显示环境单测。
/// </summary>
public sealed partial class SidebarViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _main;
    private readonly Action<string> _navigate;
    private readonly IReadOnlyList<PageDescriptor> _globalPages;

    /// <summary>扁平化后的可视行（分组头 + 模块 + 全局）。</summary>
    public ObservableCollection<SidebarRow> Rows { get; } = new();

    /// <summary>外壳视图模型（工具条按钮命令来源：退出/应用日志/一键启停/折叠）。</summary>
    public ShellViewModel Shell { get; }

    /// <summary>搜索关键字（空 = 显示全部）。</summary>
    [ObservableProperty]
    private string _filterText = string.Empty;

    /// <summary>侧边栏是否展开（折叠 = 只留图标列）。</summary>
    [ObservableProperty]
    private bool _isExpanded = true;

    /// <summary>是否有可显示的行（空搜索结果 → 显示空态）。</summary>
    [ObservableProperty]
    private bool _hasRows;

    /// <summary>当前激活页 Id（由导航服务回调注入，不在本类内部推测）。</summary>
    [ObservableProperty]
    private string? _activePageId;

    /// <summary>列表选中行（双向绑定 ListBox.SelectedItem；变化即导航，支持键盘上下键切页）。</summary>
    [ObservableProperty]
    private SidebarRow? _selectedRow;

    /// <summary>构造侧边栏视图模型。</summary>
    /// <param name="main">主视图模型（模块分组数据源）。</param>
    /// <param name="shell">外壳视图模型（工具条命令）。</param>
    /// <param name="globalPages">全局页条目（注册表 ByGroup("global")）。</param>
    /// <param name="navigate">导航回调（通常为 <c>nav.Navigate</c>；空 Id 忽略）。</param>
    public SidebarViewModel(
        MainViewModel main,
        ShellViewModel shell,
        IReadOnlyList<PageDescriptor> globalPages,
        Action<string> navigate)
    {
        _main = main;
        Shell = shell;
        _globalPages = globalPages;
        _navigate = navigate;
        Rebuild();
        _main.Reloaded += Rebuild;
    }

    /// <summary>按当前数据与过滤条件重建行列表。</summary>
    public void Rebuild()
    {
        foreach (var old in Rows)
            old.Detach();
        Rows.Clear();

        var keyword = FilterText.Trim();

        // 全局页排在最前：它们是"应用级"入口（总览/设置/诊断/关于），而且默认着陆页就是其中之一。
        // v2 初版把全局页放在 71 个模块之后，结果打开应用时侧边栏看不到当前页——
        // 用户既找不到设置，也不知道自己在哪（截图实测：激活"启动组"，列表里却没有它）。
        // 单个滚动区不变，只是把"应用入口"放在"模块清单"之前，符合从上到下的阅读顺序。
        foreach (var page in _globalPages)
        {
            if (keyword.Length > 0 && !page.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                continue;
            var row = SidebarRow.ForGlobal(page);
            row.IsExpanded = IsExpanded;
            row.IsActive = page.Id == ActivePageId;
            Rows.Add(row);
        }

        // 第一个模块分组前画分隔线（全局区与模块区的分界）。
        var firstGroup = true;

        foreach (var group in _main.Groups)
        {
            var title = UiStrings.CategoryName(group.Category.ToString());
            IReadOnlyList<ModuleItem> matched = keyword.Length == 0
                ? group.Items
                : group.Items.Where(i => i.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToArray();

            if (matched.Count == 0)
                continue;

            // 折叠态且未搜索时不显示分组标题：64px 宽里只剩标题，读不出结构。
            // 有搜索关键字时保留标题，否则搜出来的项会连成一片、看不出属于哪一类。
            if (IsExpanded || keyword.Length > 0)
            {
                var header = SidebarRow.Header(title);
                header.IsGroupFirst = firstGroup;
                firstGroup = false;
                Rows.Add(header);
            }

            foreach (var item in matched)
            {
                if (!item.IsSidebarVisible)
                    continue;
                var row = SidebarRow.ForModule(item);
                row.IsExpanded = IsExpanded;
                Rows.Add(row);
            }
        }

        HasRows = Rows.Count > 0;
        ApplyActive();
    }

    /// <summary>由导航服务回调：记录当前页并同步全局行激活态。</summary>
    /// <param name="pageId">当前页 Id（null=无）。</param>
    public void SetActive(string? pageId)
    {
        ActivePageId = pageId;
        ApplyActive();
    }

    /// <summary>释放对主视图模型的订阅与各行的模块订阅。</summary>
    public void Dispose()
    {
        _main.Reloaded -= Rebuild;
        foreach (var row in Rows)
            row.Detach();
    }

    partial void OnFilterTextChanged(string value) => Rebuild();

    partial void OnIsExpandedChanged(bool value) => Rebuild();

    // 列表选中变化 → 导航（键盘上下键与鼠标点击走同一条路径，行为一致）。
    // 注意：SetActive 只改行的 IsActive，不回写 SelectedRow，因此不会形成"选中↔激活"回环。
    partial void OnSelectedRowChanged(SidebarRow? value)
    {
        if (value is null || !value.IsNavigable)
            return;

        if (value.Module is { } module)
        {
            _main.SelectModule(module);
            _navigate("module:" + module.Flag.Name);
            return;
        }

        if (value.PageId is { Length: > 0 } id)
            _navigate(id);
    }

    // 激活态：所有行都由 ActivePageId 推出（模块页 Id 形如 "module:<flag>"）。
    // 不做"按 Kind 分别处理再合并"的双源判断——那正是两行同时高亮的成因。
    private void ApplyActive()
    {
        foreach (var row in Rows)
        {
            row.IsActive = row.Kind switch
            {
                SidebarRowKind.Module when row.Module is { } module
                    => ActivePageId == "module:" + module.Flag.Name,
                SidebarRowKind.Global => row.PageId == ActivePageId,
                _ => false,
            };
        }
    }
}
