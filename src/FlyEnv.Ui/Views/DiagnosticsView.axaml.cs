using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FlyEnv.Application.Events;
using FlyEnv.Core.Events;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 诊断中心页 code-behind：UI 在 DiagnosticsView.axaml；本文件仅逻辑
/// （EventBus 订阅、30s 定时刷新；空态互斥已交给 VM 的 HasAlerts 绑定）。
/// </summary>
public partial class DiagnosticsView : UserControl, System.IDisposable
{
    private readonly System.IDisposable _alertSub = null!;
    private readonly DispatcherTimer _timer = null!;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public DiagnosticsView() => InitializeComponent();

    public DiagnosticsView(DiagnosticsViewModel vm, IEventBus events)
    {
        InitializeComponent();
        DataContext = vm;

        // 首次进入自动刷新（免手动点）。
        vm.RefreshCommand.Execute(null);

        // 30s 定时刷新（A7 聚合走缓存，成本低）。
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background,
            (_, _) => vm.RefreshCommand.Execute(null));
        _timer.Start();

        // 订阅告警广播 → UI 线程 marshal → VM 插入最新在前。
        _alertSub = events.Subscribe<ServiceAlerted>((e, _) =>
        {
            Dispatcher.UIThread.Post(() => vm.OnAlert(e));
            return Task.CompletedTask;
        });
    }

    /// <summary>实现 IDisposable：停定时器 + 取消事件订阅。</summary>
    public void Dispose()
    {
        _timer.Stop();
        _alertSub.Dispose();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
