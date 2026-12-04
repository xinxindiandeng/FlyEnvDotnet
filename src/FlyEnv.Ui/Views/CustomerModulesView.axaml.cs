using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>自定义模块管理页 code-behind：UI 在 CustomerModulesView.axaml；本文件仅注入 VM。</summary>
public partial class CustomerModulesView : UserControl
{
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public CustomerModulesView() => InitializeComponent();

    /// <summary>构造并绑定 VM。</summary>
    /// <param name="vm">管理页 VM。</param>
    public CustomerModulesView(CustomerModuleManagerViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
