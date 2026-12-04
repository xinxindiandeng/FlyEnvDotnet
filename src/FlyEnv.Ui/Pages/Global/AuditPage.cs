using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>审计查询页组件（global:audit）。</summary>
public sealed class AuditPage : PageComponentBase
{
    private readonly AuditQueryView _view;

    public AuditPage(AuditQueryViewModel vm)
    {
        _view = new AuditQueryView(vm);
    }

    public override string Id => "global:audit";
    public override string Title => UiStrings.TabAudit;
    public override string Icon => "📋";
    public override Control View => _view;
}
