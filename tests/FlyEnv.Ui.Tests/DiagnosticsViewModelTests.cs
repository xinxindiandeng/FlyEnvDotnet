using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// X4 诊断中心 VM 单测（P4 步骤 5，验收 8）。
/// 覆盖：矩阵仅含运行中服务并回退选中、无运行服务状态、告警流最新在前且限量、
/// 内存曲线投影（采样 → 距现在分钟/MB）与回看窗口传递。
/// </summary>
public sealed class DiagnosticsViewModelTests
{
    private static readonly ModuleFlag Nginx = new("nginx");
    private static readonly ModuleFlag Redis = new("redis");

    // ---- 测试替身 ----

    /// <summary>运行态查表替身：按模块名登记运行中（null=未运行）。</summary>
    private sealed class StubStates : IRuntimeStateLookup
    {
        public HashSet<string> Running { get; } = new();

        public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag) =>
            Running.Contains(flag.Name)
                ? new ServiceRuntimeEntry { Flag = flag, Version = "1.0", Pid = 42, State = ServiceRunState.Running }
                : null;
    }

    // 健康探针替身：统一返回给定状态。
    private static Task<ServiceHealth> Probe(ModuleFlag flag, HealthStatus status) =>
        Task.FromResult(new ServiceHealth { Flag = flag, Status = status });

    // VM 构造捷径（曲线切片可捕获回看参数）。
    private static DiagnosticsViewModel NewVm(
        StubStates states, Func<ModuleFlag, HealthStatus> probe,
        out List<(ModuleFlag Flag, TimeSpan Lookback)> slices,
        IReadOnlyList<MetricsSample>? samples = null)
    {
        var captured = new List<(ModuleFlag, TimeSpan)>();
        slices = captured;
        IReadOnlyList<MetricsSample> Slice(ModuleFlag flag, TimeSpan lookback)
        {
            captured.Add((flag, lookback));
            return samples ?? Array.Empty<MetricsSample>();
        }
        return new DiagnosticsViewModel(new[] { Nginx, Redis }, states, (f, _) => Probe(f, probe(f)), Slice);
    }

    // ---- 用例 ----

    [Fact]
    public async Task Refresh_Should_Matrix_Running_Only_And_Fallback_Select_First()
    {
        var states = new StubStates { Running = { "nginx" } };
        var vm = NewVm(states, _ => HealthStatus.Healthy, out _);

        await vm.RefreshAsync(CancellationToken.None);

        vm.HealthMatrix.Should().ContainSingle();
        vm.HealthMatrix[0].Flag.Name.Should().Be("nginx");
        vm.HealthMatrix[0].Status.Should().Be(HealthStatus.Healthy);
        vm.RunningModules.Should().ContainSingle(f => f.Name == "nginx");
        vm.SelectedModule.Should().Be(Nginx); // 未选中 → 回退首个运行模块
        vm.StatusText.Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_NoRunning_Should_Clear_And_Set_Status()
    {
        var vm = NewVm(new StubStates(), _ => HealthStatus.Healthy, out _);

        await vm.RefreshAsync(CancellationToken.None);

        vm.HealthMatrix.Should().BeEmpty();
        vm.RunningModules.Should().BeEmpty();
        vm.SelectedModule.Should().BeNull();
        vm.StatusText.Should().Be(UiStrings.DiagNoRunning);
        vm.MemoryCurve.Should().BeEmpty();
    }

    [Fact]
    public void OnAlert_Should_Insert_Newest_First_And_CapAt200()
    {
        var vm = NewVm(new StubStates(), _ => HealthStatus.Healthy, out _);
        var baseTime = DateTimeOffset.UtcNow;

        for (var i = 0; i < 205; i++)
        {
            vm.OnAlert(new ServiceAlerted
            {
                Flag = Nginx,
                AlertKey = "health",
                Severity = HealthStatus.Degraded,
                Detail = $"d{i}",
                At = baseTime.AddSeconds(i),
            });
        }

        vm.Alerts.Should().HaveCount(200); // 超限丢最旧
        vm.Alerts[0].Detail.Should().Be("d204"); // 最新在前
        vm.Alerts[^1].Detail.Should().Be("d5");
    }

    [Fact]
    public async Task Refresh_Should_Project_Curve_With_Default_Lookback()
    {
        var states = new StubStates { Running = { "nginx" } };
        var now = DateTimeOffset.UtcNow;
        var samples = new[]
        {
            new MetricsSample { Flag = Nginx, Metrics = new ServiceMetrics { RssBytes = 100L * 1024 * 1024 }, At = now.AddMinutes(-10) },
            new MetricsSample { Flag = Nginx, Metrics = new ServiceMetrics { RssBytes = 50L * 1024 * 1024 }, At = now },
        };
        var vm = NewVm(states, _ => HealthStatus.Healthy, out var slices, samples);

        await vm.RefreshAsync(CancellationToken.None);

        // 切片以默认回看 60 分钟请求选中模块（可重复触发：选中变化/刷新）。
        slices.Should().NotBeEmpty();
        slices[^1].Flag.Should().Be(Nginx);
        slices[^1].Lookback.Should().Be(TimeSpan.FromMinutes(60));

        vm.MemoryCurve.Should().HaveCount(2);
        vm.MemoryCurve.Should().OnlyContain(p => p.Megabytes > 49 && p.Megabytes < 101); // 字节 → MB 投影
        vm.MemoryCurve[0].MinutesAgo.Should().BeApproximately(10, 0.5); // 升序时间 → 距现在分钟递减
        vm.MemoryCurve[^1].MinutesAgo.Should().BeLessThan(0.5);
    }

    [Fact]
    public void OpenLogs_Should_Navigate_To_AlertModule()
    {
        var vm = NewVm(new StubStates(), _ => HealthStatus.Healthy, out _);
        ModuleFlag? navigated = null;
        vm.NavigateToLogs = f => navigated = f;

        // 已注册模块的告警行 → 回调收到该模块（定位入口，P4 结转 #6）。
        vm.OpenLogsCommand.Execute(new DiagnosticsViewModel.AlertRow(
            DateTimeOffset.UtcNow, "nginx", "logSurge", HealthStatus.Degraded, "激增"));
        navigated.Should().NotBeNull();
        navigated!.Value.Name.Should().Be("nginx");

        // 未注册模块（告警过期/已卸载）：不导航。
        navigated = null;
        vm.OpenLogsCommand.Execute(new DiagnosticsViewModel.AlertRow(
            DateTimeOffset.UtcNow, "ghost", "logSurge", HealthStatus.Degraded, "激增"));
        navigated.Should().BeNull();
    }

    [Fact(DisplayName = "告警空态互斥：无告警时列表不显示（否则白底压住占位文字）")]
    public void HasAlerts_Should_Toggle_List_And_Placeholder()
    {
        // 实测缺陷：ListBox 常显时，空列表会画一整条 Surface 白底，占位文字被压在下面
        // 完全不可见——"无告警"状态在界面上是一块空白（像素门禁的 diagnostics.png 里可见）。
        // 所以可见性必须由数据决定，而不是靠叠放顺序。
        var vm = NewVm(new StubStates(), _ => HealthStatus.Healthy, out _);
        vm.HasAlerts.Should().BeFalse();

        vm.OnAlert(new ServiceAlerted
        {
            Flag = Nginx,
            AlertKey = "logSurge",
            Severity = HealthStatus.Degraded,
            Detail = "日志激增",
            At = DateTimeOffset.UtcNow,
        });

        vm.HasAlerts.Should().BeTrue();
        vm.Alerts.Should().ContainSingle();
    }

    [Fact]
    public void Lookback_Change_Should_Reload_Curve_With_New_Window()
    {
        var states = new StubStates { Running = { "nginx" } };
        var vm = NewVm(states, _ => HealthStatus.Healthy, out var slices);

        vm.SelectedModule = Nginx; // 触发首次加载（默认 60 分钟）
        var before = slices.Count;
        vm.LookbackMinutes = 15;

        slices.Count.Should().Be(before + 1);
        slices[^1].Lookback.Should().Be(TimeSpan.FromMinutes(15));
    }
}
