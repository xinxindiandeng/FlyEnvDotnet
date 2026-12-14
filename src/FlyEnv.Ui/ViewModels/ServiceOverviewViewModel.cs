using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Events;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 服务总览页视图模型（跨模块服务一览）。
/// 数据面复用 <see cref="ModuleItem"/>（运行态/已安装/启停命令）+ <see cref="ModuleGroup"/> 分组；
/// 仅列出具服务生命周期的模块（registry.LifecycleFlags，对齐 demo ServiceManager 语义）。
/// 顶部一键启停/刷新（防重入、失败聚结，与 ShellViewModel 同语义）；
/// 常驻订阅 <see cref="ServiceStatusChanged"/> 实时刷新行运行态与运行计数。
/// 无 Avalonia 依赖 → 可在无显示环境单测。
/// </summary>
public sealed partial class ServiceOverviewViewModel : ObservableObject, IDisposable
{
    private readonly ModuleRuntimeStore _runtime;
    private readonly IReadOnlyList<ModuleItem> _items;
    private readonly IReadOnlyList<ModuleFlag> _lifecycleFlags;
    private readonly IDisposable? _statusSubscription;

    /// <summary>按分类分组的服务模块（顺序稳定：分类枚举序 + 模块名序）。</summary>
    public ObservableCollection<ModuleGroup> Groups { get; }

    /// <summary>服务模块总数。</summary>
    public int TotalServices { get; }

    /// <summary>
    /// 是否有服务可列（空态与列表二选一）。
    /// 用布尔属性而不是带参数的转换器：v2 之前这里写的是
    /// <c>ConverterParameter=invert</c>，而转换器只认 <c>not</c> —— 两个分支同时判 false，
    /// 整页在"有服务"和"无服务"两种情况下都是空白（且没有任何报错）。参数拼写这种
    /// 纯字符串约定不该出现在可见性判据里。
    /// </summary>
    public bool HasServices => TotalServices > 0;

    /// <summary>是否忙碌（一键启停闸门）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunBulk))]
    private bool _isBusy;

    /// <summary>批量启停按钮可用性（非忙碌时可用；命令内部另有防重入）。</summary>
    public bool CanRunBulk => !IsBusy;

    /// <summary>最近批量操作结果文本。</summary>
    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>运行中服务数。</summary>
    [ObservableProperty]
    private int _runningCount;

    /// <summary>已安装服务数（随 Refresh 刷新；顶部指标瓦片用）。</summary>
    public int InstalledCount => _items.Count(i => i.IsInstalled);

    /// <summary>摘要文本（"{0} 个服务 · {1} 运行中"）。</summary>
    public string ModuleSummary
        => string.Format(CultureInfo.CurrentCulture, UiStrings.OverviewSummary, TotalServices, RunningCount);

    /// <summary>构造服务总览视图模型。</summary>
    /// <param name="registry">模块注册表（生命周期服务模块列表）。</param>
    /// <param name="runtime">模块运行态门面（组合根统一注入；行状态/批量启停共用）。</param>
    /// <param name="events">事件总线（常驻订阅服务状态变更；null=不订阅）。</param>
    public ServiceOverviewViewModel(
        IModuleRegistry registry,
        ModuleRuntimeStore runtime,
        IEventBus? events = null)
    {
        _runtime = runtime;
        _lifecycleFlags = registry.LifecycleFlags();

        // 仅服务生命周期模块（数据驱动分组；无 if-flag 硬编码）。
        _items = registry.All
            .Where(d => d.IsService)
            .OrderBy(d => d.Category)
            .ThenBy(d => d.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new ModuleItem(d, runtime))
            .ToArray();
        TotalServices = _items.Count;
        Groups = new ObservableCollection<ModuleGroup>(
            _items.GroupBy(i => i.Descriptor.Category)
                .Select(g => new ModuleGroup(g.Key, g.ToArray())));
        RunningCount = runtime.RunningServices().Count;

        if (events is not null)
            _statusSubscription = events.Subscribe<ServiceStatusChanged>(OnServiceStatusChanged);
    }

    /// <summary>全部启动（对生命周期服务逐个启动；任一失败仅聚结提示，不中断）。</summary>
    [RelayCommand]
    private async Task StartAllAsync() => await RunAllAsync(start: true).ConfigureAwait(true);

    /// <summary>全部停止（对运行中服务逐个停止；任一失败仅聚结提示，不中断）。</summary>
    [RelayCommand]
    private async Task StopAllAsync() => await RunAllAsync(start: false).ConfigureAwait(true);

    /// <summary>刷新全部行（已安装/运行态）与运行计数。</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            foreach (var item in _items)
            {
                if (item.IsService)
                    await item.RefreshStateCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
            RefreshRunningCount();
        }
        finally { IsBusy = false; }
    }

    /// <summary>释放常驻订阅。</summary>
    public void Dispose() => _statusSubscription?.Dispose();

    // 状态事件 → 匹配模块项刷新运行态 + 运行计数（marshal 同 MainViewModel）。
    private System.Threading.Tasks.Task OnServiceStatusChanged(ServiceStatusChanged e, System.Threading.CancellationToken _)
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

    private void ApplyStatus(ServiceStatusChanged e)
    {
        foreach (var item in _items)
        {
            if (item.Descriptor.Flag == e.Flag)
                item.OnStatusChanged(e);
        }
        RefreshRunningCount();
    }

    private void RefreshRunningCount()
    {
        RunningCount = _runtime.RunningServices().Count;
        OnPropertyChanged(nameof(ModuleSummary));
        OnPropertyChanged(nameof(InstalledCount));
    }

    // 一键启停：版本解析与逐服务启停统一走 ModuleRuntimeStore；本层只管忙碌闸门/文案/计数。
    private async Task RunAllAsync(bool start)
    {
        if (IsBusy)
            return; // 防重入
        IsBusy = true;
        StatusText = UiStrings.StatusReady;
        try
        {
            var failures = await _runtime.RunAllAsync(_lifecycleFlags, start).ConfigureAwait(true);

            StatusText = failures == 0
                ? start ? UiStrings.ModuleAllStarted : UiStrings.ModuleAllStopped
                : string.Format(CultureInfo.CurrentCulture, UiStrings.ModuleOpsFailed, failures);
        }
        finally
        {
            RefreshRunningCount();
            IsBusy = false;
        }
    }
}
