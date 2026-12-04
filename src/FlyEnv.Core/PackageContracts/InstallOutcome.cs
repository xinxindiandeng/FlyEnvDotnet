namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 安装结果（Core 契约，供模块层 IInstallableModule 使用）。
/// Application 层 PackageManager 的安装结果经适配器映射为本类型；
/// 保持 M→C 分层：模块不得依赖 Application。
/// </summary>
public sealed record InstallOutcome
{
    /// <summary>是否成功（终态）。</summary>
    public bool Succeeded { get; init; }

    /// <summary>失败原因（Succeeded=false 时）。</summary>
    public string? Error { get; init; }

    /// <summary>解压目录（Succeeded=true 时；paths.modules/&lt;app&gt;/&lt;version&gt;/）。</summary>
    public string? ExtractDir { get; init; }
}
