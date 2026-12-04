namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 下载传输契约（I11 / 编程规范 §11 AOT 友好）。
/// 流式下载到目标目录、断点续传、SHA256 校验、失败清理；不抛业务异常（返回 DownloadResult）。
/// </summary>
public interface IDownloadService
{
    /// <summary>
    /// 下载单个包（含续传与校验）。
    /// </summary>
    /// <param name="request">下载请求。</param>
    /// <param name="progress">进度推送（可为 null）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>下载结果（成功/失败均不抛）。</returns>
    Task<DownloadResult> DownloadAsync(
        DownloadRequest request,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct);
}
