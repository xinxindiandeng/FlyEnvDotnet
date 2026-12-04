using Avalonia.Controls;
using FlyEnv.Application.Events;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>诊断中心页组件（global:diagnostics）。</summary>
public sealed class DiagnosticsPage : PageComponentBase
{
    private readonly DiagnosticsView _view;

    public DiagnosticsPage(DiagnosticsViewModel vm, IEventBus events)
    {
        _view = new DiagnosticsView(vm, events);
    }

    public override string Id => "global:diagnostics";
    public override string Title => UiStrings.TabDiagnostics;
    public override string Icon => "🧰";
    public override Control View => _view;
}
