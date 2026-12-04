using Avalonia.Controls;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Modules;

/// <summary>
/// 模块页组件（module:&lt;flag&gt;）：模块主视图（服务/包管理/配置/错误日志/访问日志 + 扩展位页签）。
/// 扩展位从注册表按 Category/Flag 匹配（IsExtension 页面），惰性转 TabSpec 注入 ModuleView。
/// </summary>
public sealed class ModulePage : PageComponentBase
{
    private readonly ModuleView _view;
    private readonly ModuleDescriptor _descriptor;

    public ModulePage(
        ModuleDescriptor descriptor,
        PackageManager manager,
        IPlatformInfo platform,
        ModuleRuntimeStore runtime,
        FlyEnv.Application.Events.IEventBus events,
        IPackageStore store,
        string logsDir,
        string downloadsDir,
        IPageRegistry registry,
        string modulesDir = "")
    {
        _descriptor = descriptor;
        // 扩展位：注册表中 Category/Flag 匹配的扩展页面 → TabSpec（ContentFactory 惰性，规避 UI 线程提前初始化）。
        var extensionTabs = registry.All()
            .Where(d => d.IsExtension
                && (d.Category is null || d.Category == descriptor.Category)
                && (d.Flag is null || d.Flag == descriptor.Flag))
            .Select(d => new TabSpec
            {
                Header = d.Title,
                ContentFactory = () => d.Factory(), // FUNC-07：返回 IPageComponent 供 ModuleView 惰性创建+释放
            })
            .ToList();
        _view = new ModuleView(descriptor, manager, platform, runtime, events, store, logsDir, downloadsDir, extensionTabs, modulesDir);
    }

    public override string Id => "module:" + _descriptor.Flag.Name;
    public override string Title => ModuleUiMeta.DisplayName(_descriptor);
    public override string Icon => string.Empty; // 模块行显示名派生标记（不用页面字形）
    public override Control View => _view;
    public override void Dispose() => _view.Dispose();
}
