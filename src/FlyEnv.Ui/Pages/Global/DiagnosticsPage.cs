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

    // 页面被 LRU 淘汰时必须停掉视图的 30s 定时器/事件订阅，否则旧视图继续刷新共享 VM。
    public override void Dispose() => _view.Dispose();
}
