using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>侧边栏模块分组（P8 界面 01 §3 数据模型）。</summary>
public sealed record ModuleGroup(ModuleCategory Category, IReadOnlyList<ModuleItem> Items)
{
    /// <summary>组内模块数（XAML 绑定用；数组的 Count 是显式接口实现，反射绑定取不到）。</summary>
    public int Count => Items.Count;
}

/// <summary>
/// 主窗口视图模型（X4 / P8 界面 00-01）。
/// 承载按 <see cref="ModuleCategory"/> 分组的模块列表（数据来自组合根透传的
/// <see cref="ModuleDescriptor"/>，UI 不硬编码任何模块名）。
/// 决策：模块项含运行态/已安装/启停命令（ModuleItem 自持），VM 只做分组装配。
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly ModuleRuntimeStore _runtime;

    /// <summary>按分类分组的模块（顺序稳定：分类枚举序 + 模块名序）。</summary>
    public ObservableCollection<ModuleGroup> Groups { get; } = new();

    /// <summary>
    /// 全部模块项（分组扁平化，供遍历/统计）。
    /// 用可观察集合：自定义模块在运行期增删改（<see cref="Reload"/>）时，
    /// 设置页的「模块显隐」等绑定方无需重建即可同步。
    /// </summary>
    public ObservableCollection<ModuleItem> AllItems { get; } = new();

    /// <summary>模块集合重建完成（侧栏控件命令式构建，需据此重建分组控件）。</summary>
    public event Action? Reloaded;

    /// <summary>当前选中模块项。</summary>
    [ObservableProperty]
    private ModuleItem? _selectedModule;

    private readonly IDisposable? _statusSubscription;

    /// <summary>构造主视图模型。</summary>
    /// <param name="descriptors">已注册模块描述符（组合根透传，X7 生成 + 扩展注册）。</param>
    /// <param name="runtime">模块运行态门面（组合根统一注入；模块项启停/已安装判定共用）。</param>
    /// <param name="events">事件总线（FUNC-05：常驻订阅 ServiceStatusChanged，顶部一键启停后侧栏运行态稳定同步；null=不订阅）。</param>
    public MainViewModel(
        IReadOnlyList<ModuleDescriptor> descriptors,
        ModuleRuntimeStore runtime,
        FlyEnv.Application.Events.IEventBus? events = null)
    {
        _runtime = runtime;
        Fill(descriptors);

        // 常驻订阅：任一服务状态变化 → 广播到全部侧栏 ModuleItem（marshal 到 UI 线程）。
        if (events is not null)
            _statusSubscription = events.Subscribe<FlyEnv.Core.Events.ServiceStatusChanged>(OnServiceStatusChanged);

        SelectModule(AllItems.FirstOrDefault());
    }

    /// <summary>
    /// 按最新注册表重建模块集合（自定义模块增删改后调用）。
    /// 描述符未变的模块复用原 <see cref="ModuleItem"/> 实例（保留运行态/显隐/选中），
    /// 描述符变化者重建（显示名等元数据是只读属性，无法原地改）。
    /// </summary>
    /// <param name="descriptors">最新模块描述符集合（通常为 <c>IModuleRegistry.All</c>）。</param>
    public void Reload(IReadOnlyList<ModuleDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var selectedFlag = SelectedModule?.Descriptor.Flag;
        var existing = AllItems.ToDictionary(static i => i.Descriptor.Flag);

        AllItems.Clear();
        foreach (var d in Order(descriptors))
        {
            AllItems.Add(existing.TryGetValue(d.Flag, out var old) && old.Descriptor == d
                ? old
                : new ModuleItem(d, _runtime));
        }

        Groups.Clear();
        foreach (var group in AllItems.GroupBy(static i => i.Descriptor.Category))
            Groups.Add(new ModuleGroup(group.Key, group.ToArray()));

        // 选中项被删除时回退到首个模块（避免侧栏无高亮而内容区仍显示已删页）。
        SelectModule(AllItems.FirstOrDefault(i => i.Descriptor.Flag == selectedFlag) ?? AllItems.FirstOrDefault());
        Reloaded?.Invoke();
    }

    // 分组组装：分类枚举序 + 组内显式 Order（P1-1：对齐 demo asideIndex）+ 模块名稳定排序。
    private void Fill(IReadOnlyList<ModuleDescriptor> descriptors)
    {
        foreach (var d in Order(descriptors))
            AllItems.Add(new ModuleItem(d, _runtime));

        foreach (var group in AllItems.GroupBy(static i => i.Descriptor.Category))
            Groups.Add(new ModuleGroup(group.Key, group.ToArray()));
    }

    private static IEnumerable<ModuleDescriptor> Order(IReadOnlyList<ModuleDescriptor> descriptors)
        => descriptors
            .OrderBy(static d => d.Category)
            .ThenBy(static d => d.Order)
            .ThenBy(static d => d.Flag.Name, StringComparer.OrdinalIgnoreCase);

    // 状态事件 → 匹配模块项刷新运行态。
    // marshal 策略：无 UI 循环（测试环境）或已在 UI 线程 → 直接执行；生产后台线程 → Post 到 UI 线程。
    private System.Threading.Tasks.Task OnServiceStatusChanged(FlyEnv.Core.Events.ServiceStatusChanged e, System.Threading.CancellationToken _)
    {
        // 无 Application（单测）直接执行：Avalonia 12 起 Dispatcher.SupportsRunLoops 恒为 true，
        // 仅凭它判断会把测试环境误当"有 UI 循环"，事件被 Post 到一个没人泵的队列里。
        var dispatcher = Avalonia.Threading.Dispatcher.UIThread;
        if (Avalonia.Application.Current is null || dispatcher.CheckAccess())
            ApplyStatus(e);
        else
            dispatcher.Post(() => ApplyStatus(e));
        return System.Threading.Tasks.Task.CompletedTask;
    }

    private void ApplyStatus(FlyEnv.Core.Events.ServiceStatusChanged e)
    {
        foreach (var item in AllItems)
        {
            if (item.Descriptor.Flag == e.Flag)
                item.OnStatusChanged(e);
        }
    }

    /// <summary>释放常驻订阅（窗口关闭时调用）。</summary>
    public void Dispose() => _statusSubscription?.Dispose();

    /// <summary>选中模块项（侧边栏高亮 + 主内容区装配；null=无选中）。</summary>
    /// <param name="item">目标模块项。</param>
    public void SelectModule(ModuleItem? item)
    {
        if (SelectedModule is not null)
            SelectedModule.IsSelected = false;
        SelectedModule = item;
        if (item is not null)
            item.IsSelected = true;
    }
}
