using Avalonia.Controls;
using FlyEnv.Ui.Controls;

namespace FlyEnv.Ui.Shell;

/// <summary>标题栏区域（Shell 层）：包装 TitleBarControl（拖动 + 窗口控制 + 当前页标题）。</summary>
public sealed class TitleBarRegion : UserControl
{
    private readonly TitleBarControl _inner;

    public TitleBarRegion(Window window, string title)
    {
        _inner = new TitleBarControl(window, title);
        Content = _inner;
    }

    /// <summary>更新"当前页"文案（导航变化时由 MainShell 调用）。</summary>
    /// <param name="title">页面标题。</param>
    public void SetPageTitle(string? title) => _inner.SetPageTitle(title);

    public void Dispose() => _inner.Dispose();
}
