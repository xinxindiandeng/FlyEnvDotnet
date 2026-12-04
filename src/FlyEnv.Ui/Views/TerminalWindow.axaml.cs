using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 内嵌终端窗口 code-behind：外观在 TerminalWindow.axaml。
/// 这里只做三件 UI 事：打开即启动进程、回车发送输入行、输出增长时把视图滚到末尾。
/// </summary>
public partial class TerminalWindow : Window
{
    private TerminalViewModel? _vm;

    /// <summary>设计器预览用。</summary>
    public TerminalWindow() => InitializeComponent();

    /// <summary>构造终端窗口。</summary>
    /// <param name="vm">终端 VM。</param>
    public TerminalWindow(TerminalViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;

        // 打开即跑：终端窗口的语义是"我要看这条命令跑起来"，不该再点一次启动。
        Opened += async (_, _) => await vm.StartCommand.ExecuteAsync(null);

        Closed += (_, _) =>
        {
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.Dispose();
        };

        var input = this.FindControl<TextBox>("InputBox");
        if (input is not null)
            input.KeyDown += OnInputKeyDown;
    }

    // 回车 = 发送（Shift+Enter 不拦截，保持文本框默认行为）。
    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _vm is null)
            return;
        if (!_vm.SendCommand.CanExecute(null))
            return;

        _vm.SendCommand.Execute(null);
        e.Handled = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalViewModel.Output))
            ScrollOutputToEnd();
    }

    private void ScrollOutputToEnd()
    {
        var box = this.FindControl<TextBox>("OutputBox");
        var scroller = box?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        scroller?.ScrollToEnd();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
