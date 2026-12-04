using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>配置文件页签 code-behind：仅注入 ViewModel（UI 在 ConfigView.axaml）。</summary>
public partial class ConfigView : UserControl
{
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public ConfigView() => InitializeComponent();

    public ConfigView(ServiceManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
