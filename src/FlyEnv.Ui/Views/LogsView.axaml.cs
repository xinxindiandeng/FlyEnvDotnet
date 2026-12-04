using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 日志页签 code-behind：UI 在 LogsView.axaml；本文件仅首次加载逻辑
/// （kind 非空时按 error/access 过滤，对齐 demo 错误日志/访问日志页签）。
/// </summary>
public partial class LogsView : UserControl
{
    private readonly ServiceManagementViewModel? _vm;
    private readonly string? _kind;
    private readonly TextBox _logBox;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public LogsView() : this(null) { }

    public LogsView(ServiceManagementViewModel? vm, string? kind = null)
    {
        InitializeComponent();
        DataContext = vm;
        _vm = vm;
        _kind = kind;
        _logBox = this.FindControl<TextBox>("LogBox")!;

        // 首次进入自动加载日志尾部（免手动点；失败文本由 VM 返回，不会留空白）。
        _ = ReloadAsync();
    }

    // 每个页签各存各的文本：共用 VM 属性时，错误日志会被访问日志覆盖。
    private async Task ReloadAsync()
    {
        if (_vm is null)
            return;
        _logBox.Text = await _vm.ReadLogsAsync(_kind);
    }

    private void OnLoadClick(object? sender, RoutedEventArgs e) => _ = ReloadAsync();

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
