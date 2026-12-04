using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// PHP 扩展管理视图（扩展位 ext:php-ext）。
/// 仅 UI 装配（XAML）+ 逻辑入口（VM 驱动加载/切换/保存），保持前后分离。
/// </summary>
public partial class PhpExtensionView : UserControl
{
    public PhpExtensionView()
    {
        InitializeComponent();
    }

    public PhpExtensionView(PhpExtensionViewModel vm)
        : this()
    {
        DataContext = vm;
        // 页面激活即加载默认版本的扩展列表（IO 后台，无阻塞）。
        vm.RefreshCommand.Execute(null);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
