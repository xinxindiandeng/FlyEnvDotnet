namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 下载进度（IProgress 推送，X4 进度条数据源，开发文档 X4）。
/// 不可变快照；Percent 由 ReceivedBytes/TotalBytes 派生。
/// </summary>
public sealed record DownloadProgress
{
    /// <summary>下载地址。</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>已接收字节数。</summary>
    public long ReceivedBytes { get; init; }

    /// <summary>总字节数（未知时为 -1）。</summary>
    public long TotalBytes { get; init; } = -1;

    /// <summary>完成百分比（TotalBytes&lt;=0 时记为 0）。</summary>
    public int Percent => TotalBytes > 0 ? (int)(100L * ReceivedBytes / TotalBytes) : 0;

    /// <summary>是否已正常完成。</summary>
    public bool Completed { get; init; }

    /// <summary>失败原因（Completed=false 且非取消时填充）。</summary>
    public string? Error { get; init; }
}
