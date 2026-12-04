namespace FlyEnv.Application.Packages;

/// <summary>安装结果（A16 / 验收清单 8）。</summary>
public sealed record PackageInstallResult
{
    /// <summary>是否成功（下载+校验+解压+登记）。</summary>
    public bool Succeeded { get; init; }

    /// <summary>失败原因（Succeeded=false 时）。</summary>
    public string? Error { get; init; }

    /// <summary>解压目录（Succeeded=true 时）。</summary>
    public string? ExtractDir { get; init; }
}
