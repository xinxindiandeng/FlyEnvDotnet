using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 自定义模块页 code-behind：UI 在 CustomerModuleView.axaml。
/// 本文件只做视图侧装配——注入 VM、在 VM 文本与编辑器文档之间双向同步、
/// 按扩展名给配置编辑器选高亮定义、切入时刷新运行态。
/// 说明：AvaloniaEdit 的 <c>Text</c> 是普通 CLR 属性（非 Styled），无法在 XAML 里绑定，
/// 因此文本同步必须写在这里；这也是本项目「XAML 只描述外观、逻辑在 C#」的边界内。
/// </summary>
public partial class CustomerModuleView : UserControl
{
    private CustomerModuleViewModel? _vm;
    private TextEditor? _configEditor;
    private TextEditor? _logEditor;

    // 双向同步防回环：由 VM 推给编辑器时置位，编辑器 TextChanged 直接跳过。
    private bool _pushingToEditor;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public CustomerModuleView() => InitializeComponent();

    /// <summary>构造并绑定 VM（切入时刷新运行态 + 载入首个配置文件）。</summary>
    /// <param name="vm">自定义模块 VM。</param>
    public CustomerModuleView(CustomerModuleViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        _vm = vm;

        // x:Name 生成器已关闭（项目约定），控件用 FindControl 取。
        _configEditor = this.FindControl<TextEditor>("ConfigEditor");
        _logEditor = this.FindControl<TextEditor>("LogEditor");

        if (_configEditor is not null)
        {
            _configEditor.Text = vm.ConfigText;
            _configEditor.TextChanged += OnConfigEditorTextChanged;
        }
        if (_logEditor is not null)
            _logEditor.Text = vm.LogText;

        ApplyHighlighting(vm.ConfigSyntax);
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.TerminalRequested += OnTerminalRequested;
        DetachedFromVisualTree += OnDetached;

        vm.RefreshStates();
    }

    // 编辑器 → VM：用户输入即刻进入 VM，脏标记/保存按钮随之更新。
    private void OnConfigEditorTextChanged(object? sender, EventArgs e)
    {
        if (_pushingToEditor || _vm is null || _configEditor is null)
            return;
        _vm.ConfigText = _configEditor.Text;
    }

    // VM → 编辑器：换文件/还原/保存后刷新文档；语法族变化时换高亮定义。
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null)
            return;

        switch (e.PropertyName)
        {
            case nameof(CustomerModuleViewModel.ConfigText):
                if (_configEditor is not null && !string.Equals(_configEditor.Text, _vm.ConfigText, StringComparison.Ordinal))
                {
                    _pushingToEditor = true;
                    try { _configEditor.Text = _vm.ConfigText; }
                    finally { _pushingToEditor = false; }
                }
                break;

            case nameof(CustomerModuleViewModel.LogText):
                if (_logEditor is not null && !string.Equals(_logEditor.Text, _vm.LogText, StringComparison.Ordinal))
                    _logEditor.Text = _vm.LogText;
                break;

            case nameof(CustomerModuleViewModel.ConfigSyntax):
                ApplyHighlighting(_vm.ConfigSyntax);
                break;
        }
    }

    // AvaloniaEdit 只内置少数定义：json/ini(Properties)/xml 直接映射；其余（yaml/脚本/日志）保持纯文本，
    // 用错的高亮定义比没有更糟（颜色会误导）。
    private void ApplyHighlighting(string? syntax)
    {
        if (_configEditor is null)
            return;

        var definition = syntax switch
        {
            "json" => "Json",
            "ini" => "Properties",
            "xml" => "Xml",
            _ => null,
        };

        _configEditor.SyntaxHighlighting = definition is null
            ? null
            : HighlightingManager.Instance.GetDefinition(definition);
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
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.TerminalRequested -= OnTerminalRequested;
        }
        if (_configEditor is not null)
            _configEditor.TextChanged -= OnConfigEditorTextChanged;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
