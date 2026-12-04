using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 启动组管理页 code-behind：仅注入 ViewModel 与加载 XAML（标签语言定义 UI，逻辑留 cs）。
/// </summary>
public partial class StartupGroupView : UserControl
{
    /// <summary>构造启动组页。</summary>
    /// <param name="vm">启动组视图模型。</param>
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public StartupGroupView() => InitializeComponent();

    public StartupGroupView(StartupGroupViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    // 手写 InitializeComponent（运行时加载对应 .axaml；等价 Avalonia 11 生成器产物）。
    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
