using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Execution;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 诊断中心视图模型（X4 / P4 步骤 5，验收 8）。
/// 数据面三源：健康矩阵（运行态过滤 + A7 聚合查询）/ 告警流（ServiceAlerted 事件转发）/
/// 内存曲线（I6 环形缓冲 Slice）。全部经委托/窄接口注入——VM 无 Avalonia 与 Infrastructure 依赖，
/// 可在无显示环境单测（同 ServiceManagementViewModel 约定）。
/// </summary>
public sealed partial class DiagnosticsViewModel : ObservableObject
{
    /// <summary>告警流保留上限（超限丢最旧；UI 展示用途，完整历史走 A9 审计）。</summary>
    private const int MaxAlerts = 200;

    /// <summary>健康矩阵行（整表刷新重建；注册模块 ≤36 规模无性能问题）。</summary>
    public sealed record HealthRow(ModuleFlag Flag, HealthStatus Status);

    /// <summary>告警流行（最新在前）。</summary>
    public sealed record AlertRow(DateTimeOffset At, string Module, string Key, HealthStatus Severity, string Detail);

    /// <summary>内存曲线点（MinutesAgo=距现在分钟数；Megabytes=RSS）。</summary>
    public sealed record MemoryPoint(double MinutesAgo, double Megabytes);

    private readonly IReadOnlyList<ModuleFlag> _modules;
    private readonly IRuntimeStateLookup _states;
    private readonly Func<ModuleFlag, CancellationToken, Task<ServiceHealth>> _healthProbe;
    private readonly Func<ModuleFlag, TimeSpan, IReadOnlyList<MetricsSample>> _metricsSlice;
    private readonly Func<ElevationStatus>? _elevationStatus;

    /// <summary>
    /// 构造诊断中心 VM。
    /// </summary>
    /// <param name="modules">注册模块全集（组合根注入）。</param>
    /// <param name="states">运行态查表（矩阵只显示运行中服务）。</param>
    /// <param name="healthProbe">健康聚合查询（绑 A7 AggregateHealthAsync）。</param>
    /// <param name="metricsSlice">内存曲线采样查询（绑 I6 Ring.Slice）。</param>
    /// <param name="elevationStatus">
    /// 当前进程的提权状态查询（组合根绑 <c>CustomerRuntime.ElevationStatus</c>）。
    /// 用委托而不是枚举值：状态在进程生命周期内虽不变，但委托让"诊断页"与"执行项徽章"
    /// 共用同一个事实源，不会各自缓存一份而漂移。null=组合根未装配，按"不支持提权"显示。
    /// </param>
    public DiagnosticsViewModel(
        IReadOnlyList<ModuleFlag> modules,
        IRuntimeStateLookup states,
        Func<ModuleFlag, CancellationToken, Task<ServiceHealth>> healthProbe,
        Func<ModuleFlag, TimeSpan, IReadOnlyList<MetricsSample>> metricsSlice,
        Func<ElevationStatus>? elevationStatus = null)
    {
        _modules = modules;
        _states = states;
        _healthProbe = healthProbe;
        _metricsSlice = metricsSlice;
        _elevationStatus = elevationStatus;
        // 构造期就算一次：诊断页首次渲染（以及截图基线）不依赖"用户点过刷新"。
        PrivilegeText = PrivilegeDescription();
    }

    /// <summary>健康矩阵（仅运行中服务）。</summary>
    public ObservableCollection<HealthRow> HealthMatrix { get; } = new();

    /// <summary>告警事件流（最新在前，限量 200）。</summary>
    public ObservableCollection<AlertRow> Alerts { get; } = new();

    /// <summary>
    /// 是否有告警（决定「列表」与「暂无告警」谁可见）。
    /// </summary>
    /// <remarks>
    /// 交给属性而不是 code-behind 的原因有二：一是可单测（code-behind 的 IsVisible 赋值要起整套
    /// Avalonia 才能验）；二是修掉一个实测缺陷——空 ListBox 会画出一整条 Surface 白底，
    /// 原先"列表常显 + 占位叠在上面"的写法里，占位被压在白底下面**完全不可见**，
    /// 于是"无告警"状态的界面是一块空白，用户以为面板坏了。
    /// </remarks>
    [ObservableProperty]
    private bool _hasAlerts;

    /// <summary>运行中模块（内存曲线选择源）。</summary>
    public ObservableCollection<ModuleFlag> RunningModules { get; } = new();

    /// <summary>曲线选中的模块。</summary>
    [ObservableProperty]
    private ModuleFlag? _selectedModule;

    /// <summary>回看窗口分钟数（默认 60；选项由 View 提供）。</summary>
    [ObservableProperty]
    private int _lookbackMinutes = 60;

    /// <summary>回看窗口选项（分钟；View 下拉直接绑定 int 项）。</summary>
    public IReadOnlyList<int> LookbackChoices { get; } = new[] { 15, 60, 360 };

    /// <summary>内存曲线点集（X=距现在分钟，Y=MB；空=无数据）。</summary>
    [ObservableProperty]
    private IReadOnlyList<MemoryPoint> _memoryCurve = Array.Empty<MemoryPoint>();

    /// <summary>状态文本（矩阵摘要）。</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>
    /// 当前进程的权限状态文案（"管理员（已提权）"/"标准用户 · 提权项执行时会请求确认"/"不支持提权"）。
    /// </summary>
    /// <remarks>
    /// 为什么放在诊断页：isSudo 的失败原因有一半是"我以为自己是管理员"。
    /// 执行项那一行的徽章只在打开某个自定义模块页时才看得见，而"我现在到底是不是管理员"
    /// 是全局问题——诊断页是用户遇到权限类异常时第一个会来的地方。
    /// </remarks>
    [ObservableProperty]
    private string _privilegeText = string.Empty;

    /// <summary>
    /// 定位入口导航回调（P4 结转 #6 / P5 步骤 0）：主窗口注入——跳模块页并加载该模块日志尾部。
    /// null=无入口（测试最小构造）。
    /// </summary>
    public Action<ModuleFlag>? NavigateToLogs { private get; set; }

    /// <summary>告警行「查看日志」命令（定位入口，验收 P4-6）。</summary>
    /// <param name="row">告警行（按模块名解析注册表标识）。</param>
    [RelayCommand]
    private void OpenLogs(AlertRow? row)
    {
        if (row is null)
            return;
        var flag = _modules.FirstOrDefault(m => m.Name == row.Module);
        if (!string.IsNullOrEmpty(flag.Name))
            NavigateToLogs?.Invoke(flag);
    }

    // 刷新单飞标记：诊断页与设置页内嵌的诊断视图各有一个 30s 定时器（都调同一个命令），
    // 而 ICommand.Execute 不检查 CanExecute —— 两个刷新交错执行时 Clear/Add 会互相穿插，
    // 实测健康矩阵从 3 条变 6 条、9 条。这里挡住并发，别让集合被两个线程同时改写。
    private int _refreshing;

    /// <summary>刷新矩阵与曲线（View 定时器/手动按钮触发）。</summary>
    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
            return;
        try
        {
            var rows = new List<HealthRow>();
            var running = new List<ModuleFlag>();
            foreach (var flag in _modules)
            {
                if (_states.GetRuntimeState(flag) is null)
                    continue; // 未运行：不进矩阵（AggregateHealthAsync 现场探测对死服务无意义且慢）。

                running.Add(flag);
                // 不 ConfigureAwait(false)：续体回 UI 线程再改 ObservableCollection（否则跨线程改写）。
                var health = await _healthProbe(flag, ct);
                rows.Add(new HealthRow(flag, health.Status));
            }

            HealthMatrix.Clear();
            foreach (var row in rows)
                HealthMatrix.Add(row);

            RunningModules.Clear();
            foreach (var flag in running)
                RunningModules.Add(flag);

            // 曲线选中项被停止 → 回退到首个运行模块（保持曲线区有内容）。
            // 决策：先落局部变量再判空——属性判空不收窄后续访问（编译器流分析）；
            // 结构体列表 FirstOrDefault 返回 default 而非 null，空表须显式置 null。
            var selected = SelectedModule;
            if (selected is null || !running.Contains(selected.Value))
                SelectedModule = running.Count > 0 ? running[0] : null;

            StatusText = running.Count == 0 ? UiStrings.DiagNoRunning : string.Empty;
            // 权限状态顺带刷新：委托本身很便宜（WindowsElevationService 内部已缓存查询结果），
            // 但"刷新一次就重新读一次"能保证显示值不会与事实漂移（例如将来支持切换身份）。
            PrivilegeText = PrivilegeDescription();
            ReloadCurve();
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    /// <summary>把提权状态映射为界面文案（三态，与执行项徽章同一判定源）。</summary>
    private string PrivilegeDescription() => _elevationStatus?.Invoke() switch
    {
        ElevationStatus.Elevated => UiStrings.DiagPrivilegeElevated,
        ElevationStatus.NotElevated => UiStrings.DiagPrivilegeStandard,
        // null（未装配）与 Unsupported 合并：两者对用户都是"这台机器上提权不可用"。
        _ => UiStrings.DiagPrivilegeUnsupported,
    };

    /// <summary>告警事件入口（View 订阅 ServiceAlerted 后 UI 线程转发）。</summary>
    /// <param name="alert">告警事件。</param>
    public void OnAlert(ServiceAlerted alert)
    {
        Alerts.Insert(0, new AlertRow(alert.At, alert.Flag.Name, alert.AlertKey, alert.Severity, alert.Detail));
        while (Alerts.Count > MaxAlerts)
            Alerts.RemoveAt(Alerts.Count - 1);
        HasAlerts = true;
    }

    /// <summary>重载内存曲线（选中模块/回看窗口变化与刷新时调用）。</summary>
    partial void OnSelectedModuleChanged(ModuleFlag? value) => ReloadCurve();

    /// <summary>回看窗口变化 → 重载曲线。</summary>
    partial void OnLookbackMinutesChanged(int value) => ReloadCurve();

    // 曲线投影：采样 → (距现在分钟, RSS MB)。升序时间 → X 递减，View 绘制时翻转。
    private void ReloadCurve()
    {
        // 属性判空不收窄：落局部变量后使用（同 RefreshAsync）。
        var flag = SelectedModule;
        if (flag is null)
        {
            MemoryCurve = Array.Empty<MemoryPoint>();
            return;
        }

        var samples = _metricsSlice(flag.Value, TimeSpan.FromMinutes(Math.Max(1, LookbackMinutes)));
        var now = DateTimeOffset.UtcNow;
        MemoryCurve = samples
            .Select(s => new MemoryPoint((now - s.At).TotalMinutes, s.Metrics.RssBytes / 1024.0 / 1024.0))
            .ToList();
    }
}
