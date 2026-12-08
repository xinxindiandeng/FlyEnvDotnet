using Avalonia.Controls;
using FlyEnv.Application.Events;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>设置页组件（global:settings）。</summary>
public sealed class SettingsPage : PageComponentBase
{
    private readonly SettingsView _view;

    public SettingsPage(
        SettingsViewModel vm,
        StartupGroupViewModel? startupGroups = null,
        DiagnosticsViewModel? diagnostics = null,
        AuditQueryViewModel? audit = null,
        GlobalLogViewModel? logCenter = null,
        IEventBus? events = null)
    {
        _view = new SettingsView(vm, startupGroups, diagnostics, audit, logCenter, events);
    }

    public override string Id => "global:settings";
    public override string Title => UiStrings.SettingsGeneral;
    public override string Icon => "⚙";
    public override Control View => _view;

    // 设置页内嵌诊断/日志中心视图（各带定时器）；页面淘汰时要随视图一起释放。
    public override void Dispose() => _view.Dispose();
}
