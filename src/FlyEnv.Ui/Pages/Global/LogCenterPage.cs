using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>全局日志中心页组件（global:log-center）。</summary>
public sealed class LogCenterPage : PageComponentBase
{
    private readonly GlobalLogView _view;

    public LogCenterPage(GlobalLogViewModel vm)
    {
        _view = new GlobalLogView(vm);
    }

    public override string Id => "global:log-center";
    public override string Title => UiStrings.LogBtnRefresh;
    public override string Icon => "💼";
    public override Control View => _view;
}
