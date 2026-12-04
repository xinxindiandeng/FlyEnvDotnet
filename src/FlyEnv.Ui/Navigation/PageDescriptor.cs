using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Ui.Navigation;

/// <summary>
/// 页面注册表条目（导航层：数据驱动菜单的原子单位）。
/// 菜单（侧边栏分组/模块项/底部全局项）与内容切换均由注册表驱动；
/// Factory 惰性创建组件——规避 Avalonia#17672（UI 线程提前初始化）。
/// </summary>
public sealed record PageDescriptor
{
    /// <summary>页面唯一标识（"global:settings" / "module:nginx"）。</summary>
    public required string Id { get; init; }

    /// <summary>标题。</summary>
    public required string Title { get; init; }

    /// <summary>图标（emoji；侧边栏菜单）。</summary>
    public string Icon { get; init; } = "";

    /// <summary>分组键（侧边栏菜单分组；global=底部全局菜单，webserver/language/…=模块分组，其他=自定义）。</summary>
    public string? Group { get; init; }

    /// <summary>模块分类（模块页分组聚合）。</summary>
    public ModuleCategory? Category { get; init; }

    /// <summary>模块标识（模块页精确匹配）。</summary>
    public ModuleFlag? Flag { get; init; }

    /// <summary>菜单排序（小的在前；同值按 Id 稳定排序）。</summary>
    public int Order { get; init; }

    /// <summary>是否扩展位页面（按 Category/Flag 注入模块页签）。</summary>
    public bool IsExtension { get; init; }

    /// <summary>惰性创建组件（闭包捕获依赖，替代构造函数透传）。</summary>
    public required Func<IPageComponent> Factory { get; init; }
}
