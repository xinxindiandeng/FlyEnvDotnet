using Avalonia.Controls;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Modules;

/// <summary>
/// PHP 扩展管理扩展页（ext:php-ext，FUNC-04 模块独特能力代表）。
/// 经注册表 IsExtension + Flag=Php 精确注入（不污染同分类其它 Language 模块页签）。
/// </summary>
public sealed class PhpExtensionPage : PageComponentBase
{
    private readonly PhpExtensionView _view;

    public PhpExtensionPage(IPackageStore store)
    {
        _view = new PhpExtensionView(new PhpExtensionViewModel(store, ModuleFlags.Php));
    }

    public override string Id => "ext:php-ext";
    public override string Title => UiStrings.PhpExtTitle;
    public override string Icon => "🧩";
    public override Control View => _view;
}
