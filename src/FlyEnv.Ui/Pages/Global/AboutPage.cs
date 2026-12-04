using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>关于页组件（global:about；经系统菜单/托盘进入）。</summary>
public sealed class AboutPage : PageComponentBase
{
    private readonly AboutView _view;

    public AboutPage(AboutViewModel vm)
    {
        _view = new AboutView(vm);
    }

    public override string Id => "global:about";
    public override string Title => UiStrings.MenuAbout;
    public override string Icon => "ℹ";
    public override Control View => _view;
}
