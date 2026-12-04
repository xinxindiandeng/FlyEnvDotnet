namespace FlyEnv.Core.ModuleContracts;

/// <summary>
/// 模块描述符：模块的元数据快照（开发文档 C1 / A6 注册表 / X7 单一事实源）。
/// 由 [ServiceModule] 特性经 X7 源生成填充，禁止手写平行清单（P7/FLY701）。
/// </summary>
public sealed record ModuleDescriptor
{
    /// <summary>模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>模块分类（须与 PlatformProfile.module.category 一致，契约测试强校验）。</summary>
    public ModuleCategory Category { get; init; }

    /// <summary>实现类型全名（用于激活；AOT 下经源生成注册，禁反射 Activator.CreateInstance）。</summary>
    public string ImplementationType { get; init; } = string.Empty;

    /// <summary>UI 显示名（P8 界面元数据；空=由 UI 层按 Flag 映射，禁止硬编码分支）。</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>UI 图标标识（P8 界面元数据；空=由 UI 层按 Category 映射）。</summary>
    public string Icon { get; init; } = string.Empty;

    /// <summary>是否具备启停生命周期（P8 侧边栏开关显隐；默认按 Category 判定）。</summary>
    public bool IsService { get; init; } = true;

    /// <summary>
    /// 显式排序（P1-1：对齐 demo 的 asideIndex；同组内小者在前，同值按 Flag 名稳定排序；
    /// 未声明=末尾）。侧栏分组内与模块页菜单均按此排序。
    /// </summary>
    public int Order { get; init; } = int.MaxValue;

    /// <summary>
    /// 是否用户自定义模块（运行时经 <c>RegisterExtension</c> 注册，来源为
    /// <c>customer-modules.json</c>）。页面装配据此选择自定义页（无包/无平台档案），
    /// 官方模块恒为 false（X7 源生成不产出该字段）。
    /// </summary>
    public bool IsCustomer { get; init; }
}
