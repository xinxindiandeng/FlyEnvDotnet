namespace FlyEnv.Core.ModuleContracts;

/// <summary>
/// PATH 注入段（I5 环境注入声明 / 数据面）。
/// BinRelPath 为相对模块安装根的 bin 目录；Priority 决定 PATH 顺序（小=靠前）。
/// 本阶段仅登记（P3 才渲染生效）。
/// </summary>
public sealed record PathSegment
{
    /// <summary>相对安装根的 bin 路径（如 "bin"）。</summary>
    public string BinRelPath { get; init; } = string.Empty;

    /// <summary>PATH 顺序优先级（小=靠前）。</summary>
    public int Priority { get; init; }
}

/// <summary>
/// 模块环境注入声明（I5）。
/// 声明某模块安装后应向环境注入的 PATH 段与私有变量；
/// 数据面登记（ModuleEnvironmentContributions + Registry），渲染生效留 P3（A17）。
/// </summary>
public sealed record EnvironmentContributionData
{
    /// <summary>模块标识。</summary>
    public ModuleFlag Flag { get; init; } = ModuleFlag.Empty;

    /// <summary>PATH 注入段（相对安装根）。</summary>
    public IReadOnlyList<PathSegment> PathSegments { get; init; } = Array.Empty<PathSegment>();

    /// <summary>私有环境变量（键→值，不含敏感信息）。</summary>
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>();
}
