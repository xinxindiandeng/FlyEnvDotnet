using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 配置文件页签 code-behind：UI 在 ConfigView.axaml。
/// 文本同步由 CodeEditor.Text 双向绑定完成（输入即进 VM）；这里只保留
/// 「Ctrl+S 保存」这类视图级快捷键，以及设计器/宿主注入 VM。
/// </summary>
public partial class ConfigView : UserControl
{
    private readonly ServiceManagementViewModel? _vm;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public ConfigView() => InitializeComponent();

    /// <summary>构造并绑定服务配置编辑器。</summary>
    /// <param name="vm">服务管理 VM（配置文本/语法/脏标记的持有者）。</param>
    public ConfigView(ServiceManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        _vm = vm;

        // Ctrl+S 用隧道阶段处理：焦点在编辑器内部时按键不会冒泡成普通 Click。
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.S || (e.KeyModifiers & KeyModifiers.Control) == 0)
            return;
        e.Handled = true;
        if (_vm?.SaveConfigCommand.CanExecute(null) == true)
            _vm.SaveConfigCommand.Execute(null);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
