namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 下载结果（I11 DownloadService 出参）。
/// Succeeded=false 时 LocalPath 为空、Error 说明原因（不抛，P9 显式失败）。
/// </summary>
public sealed record DownloadResult
{
    /// <summary>落盘后的本地压缩包路径。</summary>
    public string LocalPath { get; init; } = string.Empty;

    /// <summary>是否成功（下载+校验+落盘）。</summary>
    public bool Succeeded { get; init; }

    /// <summary>失败原因（Succeeded=false 时）。</summary>
    public string? Error { get; init; }
}
