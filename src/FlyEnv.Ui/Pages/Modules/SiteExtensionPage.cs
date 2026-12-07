using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Modules;

/// <summary>
/// 站点管理扩展页（ext:site）：WebServer 分类模块页签扩展位（A15 SiteCoordinator 数据面）。
/// 经注册表 IsExtension + Category=WebServer 匹配注入。
/// </summary>
public sealed class SiteExtensionPage : PageComponentBase
{
    private readonly SiteManagementView _view;

    public SiteExtensionPage(SiteManagementViewModel vm)
    {
        _view = new SiteManagementView(vm);
    }

    public override string Id => "ext:site";
    public override string Title => UiStrings.SiteTab;
    public override string Icon => "🌐";
    public override Control View => _view;
}
