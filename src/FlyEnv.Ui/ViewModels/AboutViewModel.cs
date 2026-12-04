using CommunityToolkit.Mvvm.ComponentModel;
using FlyEnv.Application.Registry;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 关于页视图模型（P8 界面 11）：应用版本 + 模块统计。
/// 纯只读、无网络、无订阅 → 天然稳定；版本经程序集读取（AOT 安全）。
/// </summary>
public sealed partial class AboutViewModel : ObservableObject
{
    /// <summary>应用版本。</summary>
    public string AppVersion { get; }

    /// <summary>框架版本（.NET 运行时版本）。</summary>
    public string FrameworkVersion { get; }

    /// <summary>已注册模块数。</summary>
    public int ModuleCount { get; }

    /// <summary>模块分类数。</summary>
    public int CategoryCount { get; }

    /// <summary>版权文案。</summary>
    public string Copyright => UiStrings.AboutCopyright;

    /// <summary>构造关于页视图模型。</summary>
    /// <param name="registry">模块注册表（统计模块/分类数）。</param>
    public AboutViewModel(IModuleRegistry registry)
    {
        AppVersion = AppVersionInfo.Current;
        FrameworkVersion = System.Environment.Version.ToString();
        var all = registry.All;
        ModuleCount = all.Count;
        CategoryCount = all.Select(d => d.Category).Distinct().Count();
    }
}
