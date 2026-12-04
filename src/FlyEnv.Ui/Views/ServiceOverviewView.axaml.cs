using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 服务总览页 code-behind：UI 在 ServiceOverviewView.axaml；本文件仅装配逻辑
/// （注入 VM + 首次进入自动刷新已安装状态 + 销毁时释放 VM 常驻订阅）。
/// </summary>
public partial class ServiceOverviewView : UserControl, System.IDisposable
{
    private readonly ServiceOverviewViewModel _vm = null!;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public ServiceOverviewView() => InitializeComponent();

    public ServiceOverviewView(ServiceOverviewViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        _vm = vm;

        // 首次进入自动刷新：ModuleItem 构造期未读 store，IsInstalled 需刷新后生效。
        vm.RefreshCommand.Execute(null);
    }

    /// <summary>实现 IDisposable：释放 VM 常驻事件订阅（页面销毁时防泄漏）。</summary>
    public void Dispose() => _vm.Dispose();

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
