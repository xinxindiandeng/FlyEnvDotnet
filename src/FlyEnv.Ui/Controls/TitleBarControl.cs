using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;

namespace FlyEnv.Ui.Controls;

/// <summary>
/// 自定义标题栏（声明式）：品牌 + 当前页标题 + 窗口控制按钮。
/// 无边框窗口下整条都是拖动区：左键拖动移动窗口，双击切换最大化。
/// 窗口按钮的点击不触发拖动（按事件源是否位于 Button 内判定）。
/// 外观在 TitleBarControl.axaml；本类只处理"窗口行为"（拖动/三个窗口按钮），
/// 这类行为属于视图层职责，不进 ViewModel（VM 不该知道 Window 的存在）。
/// </summary>
public partial class TitleBarControl : UserControl
{
    private readonly Window? _window;
    private readonly TextBlock? _pageTitle;

    /// <summary>设计器预览用。</summary>
    public TitleBarControl() => InitializeComponent();

    /// <summary>构造标题栏。</summary>
    /// <param name="window">宿主窗口（窗口状态控制/拖动）。</param>
    /// <param name="title">品牌文案。</param>
    public TitleBarControl(Window window, string title) : this()
    {
        _window = window;
        _pageTitle = this.FindControl<TextBlock>("PageTitle");
        if (this.FindControl<TextBlock>("BrandText") is { } brand)
            brand.Text = title;
    }

    /// <summary>更新标题栏里的"当前页"文案（导航变化时由外壳调用）。</summary>
    /// <param name="title">页面标题（null/空 = 清空）。</param>
    public void SetPageTitle(string? title)
    {
        if (_pageTitle is not null)
            _pageTitle.Text = title ?? string.Empty;
    }

    /// <summary>释放（当前无订阅；保留以对齐外壳区域的 Dispose 约定）。</summary>
    public void Dispose()
    {
    }

    // 拖动：左键按下 → 移动窗口；双击 → 最大化/还原。
    // 点在窗口按钮上时直接返回，否则按钮按下会先触发一次 BeginMoveDrag，松手时按钮点击丢失。
    private void OnDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (_window is null)
            return;

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        _window.BeginMoveDrag(e);
    }

    private void OnMinimize(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_window is not null)
            _window.WindowState = WindowState.Minimized;
    }

    private void OnToggleMaximize(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ToggleMaximize();

    private void OnClose(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _window?.Close();

    private void ToggleMaximize()
    {
        if (_window is null)
            return;
        _window.WindowState = _window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
