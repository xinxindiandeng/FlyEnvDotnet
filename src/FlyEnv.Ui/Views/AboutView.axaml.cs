using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>关于页 code-behind：仅注入 ViewModel（UI 在 AboutView.axaml）。</summary>
public partial class AboutView : UserControl
{
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public AboutView() => InitializeComponent();

    public AboutView(AboutViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
