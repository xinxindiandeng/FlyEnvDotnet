using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>
/// 自定义模块管理页（global:customer-modules）：图形化增删改 <c>customer-modules.json</c>。
/// 与 <see cref="Modules.CustomerModulePage"/> 的分工：本页是**定义面**（编辑/保存/删除），
/// 后者是**运行面**（执行项/配置/日志）。
/// </summary>
public sealed class CustomerModulesPage : PageComponentBase
{
    private readonly CustomerModulesView _view;

    /// <summary>构造管理页。</summary>
    /// <param name="vm">管理页 VM（组合根装配，含注册表/页面表/侧栏依赖）。</param>
    public CustomerModulesPage(CustomerModuleManagerViewModel vm)
    {
        _view = new CustomerModulesView(vm);
    }

    /// <inheritdoc />
    public override string Id => "global:customer-modules";

    /// <inheritdoc />
    public override string Title => UiStrings.CustomerManage;

    /// <inheritdoc />
    public override string Icon => "🧩";

    /// <inheritdoc />
    public override Control View => _view;
}
