using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FlyEnv.Application.Events;
using FlyEnv.Core.Events;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 服务管理页 code-behind：UI 在 ServiceManagementView.axaml；本文件仅逻辑
/// （EventBus 状态订阅 + 首次自动刷新）。
/// </summary>
public partial class ServiceManagementView : UserControl, System.IDisposable
{
    private readonly System.IDisposable _subscription = null!;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public ServiceManagementView() => InitializeComponent();

    public ServiceManagementView(ServiceManagementViewModel vm, IEventBus events)
    {
        InitializeComponent();
        DataContext = vm;

        // 首次进入自动刷新版本列表（免手动点）。
        vm.RefreshCommand.Execute(null);

        // 订阅状态广播 → UI 线程 marshal → VM 更新（状态一致性）。
        _subscription = events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            Dispatcher.UIThread.Post(() => vm.OnStatusChanged(e));
            return Task.CompletedTask;
        });
    }

    /// <summary>实现 IDisposable：取消事件订阅。</summary>
    public void Dispose() => _subscription.Dispose();

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
