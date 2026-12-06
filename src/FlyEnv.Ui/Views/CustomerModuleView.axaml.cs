using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 自定义模块页 code-behind：UI 在 CustomerModuleView.axaml。
/// 配置/日志文本均由 CodeEditor.Text 绑定同步（不再手写编辑器桥）；
/// 本文件只做视图侧装配——注入 VM、把终端开窗意图转成窗口。
/// </summary>
public partial class CustomerModuleView : UserControl
{
    private CustomerModuleViewModel? _vm;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public CustomerModuleView() => InitializeComponent();

    /// <summary>构造并绑定 VM（切入时刷新运行态 + 载入首个配置文件）。</summary>
    /// <param name="vm">自定义模块 VM。</param>
    public CustomerModuleView(CustomerModuleViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        _vm = vm;

        vm.TerminalRequested += OnTerminalRequested;
        DetachedFromVisualTree += OnDetached;

        vm.RefreshStates();
    }

    // 终端开窗：VM 只发意图，窗口由视图层创建（模态于宿主窗口）。
    private void OnTerminalRequested(object? sender, TerminalViewModel terminal)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var window = new TerminalWindow(terminal);
        if (owner is not null)
            window.ShowDialog(owner);
        else
            window.Show();
    }

    private void OnDetached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (_vm is not null)
            _vm.TerminalRequested -= OnTerminalRequested;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
