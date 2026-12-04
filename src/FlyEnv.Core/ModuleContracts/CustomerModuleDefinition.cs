namespace FlyEnv.Core.ModuleContracts;

/// <summary>
/// 自定义模块执行项的命令来源（对齐 demo <c>commandType</c>）。
/// </summary>
public enum CustomerCommandType
{
    /// <summary>命令字符串（按空白切分为可执行文件 + 参数，不经 shell）。</summary>
    Command = 0,

    /// <summary>脚本文件（以文件本身为可执行入口）。</summary>
    File = 1,
}

/// <summary>自定义模块的路径条目（配置/日志；<see cref="Name"/> 为菜单显示名）。</summary>
public sealed record CustomerPathEntry
{
    /// <summary>显示名（缺省时按路径末段展示）。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>绝对路径。</summary>
    public string Path { get; init; } = string.Empty;
}

/// <summary>
/// 自定义模块执行项定义（对齐 demo <c>CustomerModuleExecItem</c>）。
/// 一个执行项 = 一条可运行的命令（一次性执行）或一个受管服务进程。
/// </summary>
public sealed record CustomerModuleExecItemDefinition
{
    /// <summary>模块内唯一标识（kebab-case）。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>显示名。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>说明文字（可空）。</summary>
    public string Comment { get; init; } = string.Empty;

    /// <summary>命令来源类型。</summary>
    public CustomerCommandType CommandType { get; init; }

    /// <summary>命令字符串（<see cref="CommandType"/> = Command 时必填）。</summary>
    public string Command { get; init; } = string.Empty;

    /// <summary>脚本文件路径（<see cref="CommandType"/> = File 时必填）。</summary>
    public string CommandFile { get; init; } = string.Empty;

    /// <summary>是否注册为受管服务（true=长驻，可启停；false=一次性执行）。</summary>
    public bool IsService { get; init; }

    /// <summary>是否需要提权（true 时界面提示；.NET 版不代输密码）。</summary>
    public bool IsSudo { get; init; }

    /// <summary>PID 落盘路径（空=不下盘）。</summary>
    public string PidPath { get; init; } = string.Empty;

    /// <summary>该执行项的配置文件列表。</summary>
    public IReadOnlyList<CustomerPathEntry> ConfigPaths { get; init; } = Array.Empty<CustomerPathEntry>();

    /// <summary>该执行项的日志文件列表。</summary>
    public IReadOnlyList<CustomerPathEntry> LogPaths { get; init; } = Array.Empty<CustomerPathEntry>();
}

/// <summary>
/// 自定义模块定义（对齐 demo <c>ModuleCustomer</c>）：用户声明的模块，运行时注册进
/// <see cref="ModuleDescriptor"/> 注册表（<c>IModuleRegistry.RegisterExtension</c>），
/// 不走 X7 源生成（官方模块单一事实源不受影响）。
/// </summary>
public sealed record CustomerModuleDefinition
{
    /// <summary>模块标识（kebab-case，全局唯一，禁止与官方模块同名）。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>显示名。</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>是否注册为受管服务（决定侧栏是否出现启停开关）。</summary>
    public bool IsService { get; init; }

    /// <summary>互斥启动（true=同一时刻只允许一个执行项运行）。</summary>
    public bool IsOnlyRunOne { get; init; }

    /// <summary>执行项列表。</summary>
    public IReadOnlyList<CustomerModuleExecItemDefinition> Items { get; init; } = Array.Empty<CustomerModuleExecItemDefinition>();

    /// <summary>模块级配置文件列表。</summary>
    public IReadOnlyList<CustomerPathEntry> ConfigPaths { get; init; } = Array.Empty<CustomerPathEntry>();

    /// <summary>模块级日志文件列表。</summary>
    public IReadOnlyList<CustomerPathEntry> LogPaths { get; init; } = Array.Empty<CustomerPathEntry>();

    /// <summary>模块标识（值对象形态；非序列化字段，由 <see cref="Id"/> 派生）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ModuleFlag Flag => new(Id);

    /// <summary>
    /// 转模块描述符（供运行时扩展注册）。
    /// 分类固定 <see cref="ModuleCategory.Other"/>（自定义模块不占用官方分类），
    /// <see cref="ModuleDescriptor.IsCustomer"/> 标记来源，页面装配据此走自定义页而非通用模块页。
    /// </summary>
    /// <remarks>
    /// <see cref="ModuleDescriptor.IsService"/> 恒为 false：自定义模块没有 PlatformProfile，
    /// 不能走平台生命周期协调器（否则「全部启动」/侧栏开关会在无档案时失败）。
    /// 它们的启停由 <c>CustomerModuleRuntime</c> 按 PID 自行管理，入口在自定义模块页内。
    /// </remarks>
    public ModuleDescriptor ToDescriptor() => new()
    {
        Flag = new ModuleFlag(Id),
        Category = ModuleCategory.Other,
        ImplementationType = string.Empty,
        DisplayName = Label,
        // 自定义模块统一图标（侧栏与专用页一致；官方模块的专属图标仍由 Flag 表提供）。
        Icon = "🧩",
        IsService = false,
        IsCustomer = true,
        Order = int.MaxValue,
    };
}
