namespace FlyEnv.Core.ModuleContracts;

/// <summary>
/// 服务模块声明特性（开发文档 M0 / X7）。
/// 标记具体模块类，由 X7 源生成器读取以生成模块注册表（ModuleCatalog），
/// 实现 P7 单一事实源——替代原始 FlyEnv 的 BaseManager if-else 分发链。
/// </summary>
/// <remarks>
/// 构造参数：flag 为规范名字符串（解析为 <see cref="ModuleFlag"/>）；category 为分类。
/// 平台差异（支持平台/启停模板/端口/bin 布局等）由同目录 PlatformProfile.json 承载，
/// 特性不再重复声明平台列表（P1-4 单一事实源）；两边分类不一致由契约测试拦截。
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class ServiceModuleAttribute : Attribute
{
    /// <summary>模块标识。</summary>
    public ModuleFlag Flag { get; }

    /// <summary>模块分类（须与 profile.module.category 一致，契约测试强校验）。</summary>
    public ModuleCategory Category { get; }

    /// <summary>UI 显示名（空=由 UI 按 Flag 兜底，如 ".NET"/"PostgreSQL"）。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>是否具备启停生命周期（false=工具型，如 git/composer/示例模块）。</summary>
    public bool IsService { get; set; } = true;

    /// <summary>
    /// 显式排序（P1-1：对齐 demo 的 asideIndex；同分组内小者在前，同值按 Flag 名稳定排序）。
    /// 未声明=int.MaxValue（排组内末尾）。
    /// </summary>
    public int Order { get; set; } = int.MaxValue;

    /// <summary>
    /// 声明一个服务模块（仅编译期注册信息；平台/启动事实源见 PlatformProfile.json）。
    /// </summary>
    /// <param name="flag">规范名（kebab-case），必须与 ModuleFlags 词汇一致。</param>
    /// <param name="category">模块分类。</param>
    public ServiceModuleAttribute(string flag, ModuleCategory category)
    {
        Flag = new ModuleFlag(flag);
        Category = category;
    }
}
