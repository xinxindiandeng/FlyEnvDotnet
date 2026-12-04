using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>软件更新页组件（global:update）。</summary>
public sealed class UpdatePage : PageComponentBase
{
    private readonly UpdateView _view;

    public UpdatePage(UpdateViewModel vm)
    {
        _view = new UpdateView(vm);
    }

    public override string Id => "global:update";
    public override string Title => UiStrings.UpdateBtnCheck;
    public override string Icon => "🔄";
    public override Control View => _view;
}
