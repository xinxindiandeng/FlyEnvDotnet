using Avalonia.Controls;
using FlyEnv.Application.Events;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>启动组页组件（global:startup-group；默认导航页）。</summary>
public sealed class StartupGroupPage : PageComponentBase
{
    private readonly StartupGroupView _view;

    public StartupGroupPage(StartupGroupViewModel vm)
    {
        _view = new StartupGroupView(vm);
    }

    public override string Id => "global:startup-group";
    public override string Title => UiStrings.SiteGroupTitle;
    public override string Icon => "🏠";
    public override Control View => _view;
}
