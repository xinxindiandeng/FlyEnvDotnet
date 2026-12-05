namespace FlyEnv.Application.Packages;

/// <summary>
/// 预取结果（只下载、不解压、不改索引）。
/// </summary>
public sealed record PackagePrefetchResult
{
    /// <summary>是否成功（下载 + 校验 + 落盘）。</summary>
    public bool Succeeded { get; init; }

    /// <summary>本地压缩包路径（成功时可直接交给 <see cref="PackageManager.InstallAsync"/>）。</summary>
    public string? LocalPath { get; init; }

    /// <summary>失败原因（成功时为空串）。</summary>
    public string Error { get; init; } = string.Empty;
}
