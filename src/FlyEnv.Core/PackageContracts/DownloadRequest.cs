using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 下载请求（I11 DownloadService 入参，开发文档 C9）。
/// 由在线版本项与平台目录构造；校验和可选（源未提供时不强校验）。
/// </summary>
public sealed record DownloadRequest
{
    /// <summary>待下载的在线版本项（含 Url/Version/SourceId）。</summary>
    public OnlineVersionItem Item { get; init; } = new();

    /// <summary>下载目标目录（paths.downloads；禁止源自行决定目录，验收常见坑）。</summary>
    public string DestinationDir { get; init; } = string.Empty;

    /// <summary>
    /// 期望 SHA256。**为空时默认拒绝下载**（不能把"没哈希"当成"校验通过"）：
    /// 源确实提供不了哈希（如 OneEnv 接口只返回 url/version）时，由调用方显式置
    /// <see cref="AllowUnverified"/>=true 放行，下载层会记一条警告。
    /// </summary>
    public string? ExpectedSha256 { get; init; }

    /// <summary>
    /// 显式放行"无哈希下载"（默认 false）。
    /// 默认值是 fail-closed：少写一个哈希就失败，而不是静默装上一份没校验过的字节。
    /// </summary>
    public bool AllowUnverified { get; init; }

    /// <summary>备用镜像下载地址（主镜像失败时自动切换，复用同一 .part 续传；空表示无 failover）。</summary>
    public string? FailoverUrl { get; init; }

    /// <summary>全局并发上限（默认 3，信号量控制，验收清单）。</summary>
    public int MaxConcurrency { get; init; } = 3;
}
