using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Infrastructure.Download;

/// <summary>
/// 下载传输（I11 / 验收清单 4）。
/// 流式下载到 paths.downloads、SHA256 校验、断点续传、全局并发信号量（默认 3）、
/// 失败清理临时文件；file:// 源走本地拷贝（LocalDir 自定义源）。不抛业务异常。
/// </summary>
public sealed class DownloadService : IDownloadService
{
    // 全局并发上限（验收清单）：所有包共享同一信号量（FLY1007 经 SemaphoreSlim）。
    private static readonly SemaphoreSlim GlobalConcurrency = new(3, 3);
    private static readonly TimeSpan PerPackageTimeout = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly IDownloadVerifier _verifier;

    /// <summary>构造下载服务。</summary>
    /// <param name="http">注入 HttpClient。</param>
    /// <param name="verifier">注入校验器。</param>
    public DownloadService(HttpClient http, IDownloadVerifier verifier)
    {
        _http = http;
        _verifier = verifier;
    }

    /// <inheritdoc />
    public async Task<DownloadResult> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var url = request.Item.Url;
        var destDir = request.DestinationDir;
        Directory.CreateDirectory(destDir);
        var name = DeriveFileName(url);
        var tempPath = Path.Combine(destDir, name + PackageFileConventions.PartTempSuffix);
        var finalPath = Path.Combine(destDir, name);

        await GlobalConcurrency.WaitAsync(ct).ConfigureAwait(false); // 全局并发闸门
        try
        {
            if (url.StartsWith(PackageFileConventions.FileUriScheme, StringComparison.OrdinalIgnoreCase))
                return await DownloadViaFileAsync(url, tempPath, finalPath, request, progress, ct).ConfigureAwait(false);

            // 镜像 failover：主镜像失败且配置了备镜像 → 切备镜像，复用同一 .part 续传。
            var hasFailover = !string.IsNullOrWhiteSpace(request.FailoverUrl);
            var result = await DownloadViaHttpAsync(url, tempPath, finalPath, request, progress, ct, keepTempOnFailure: hasFailover)
                .ConfigureAwait(false);
            if (result.Succeeded || !hasFailover || ct.IsCancellationRequested)
                return result;

            return await DownloadViaHttpAsync(request.FailoverUrl!, tempPath, finalPath, request, progress, ct, keepTempOnFailure: false)
                .ConfigureAwait(false);
        }
        finally
        {
            GlobalConcurrency.Release();
        }
    }

    // HTTP 流式下载（含断点续传 + 校验 + 落盘），失败清理。
    // keepTempOnFailure=true 时失败保留 .part（供 failover 备镜像续传）；否则失败清理。
    private async Task<DownloadResult> DownloadViaHttpAsync(string url, string tempPath, string finalPath, DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct, bool keepTempOnFailure)
    {
        var existing = File.Exists(tempPath) ? new FileInfo(tempPath).Length : 0; // ResumeState 核对
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0)
                msg.Headers.Range = new RangeHeaderValue(existing, null); // 断点续传

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(PerPackageTimeout);
            using var response = await _http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
                return Fail(url, string.Format(PackageFileConventions.HttpErrorFormat, (int)response.StatusCode));

            var remaining = response.Content.Headers.ContentLength ?? -1;
            var total = existing > 0 && remaining > 0 ? existing + remaining : remaining;

            long received = existing;
            await using (var content = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = new FileStream(tempPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                file.Seek(existing, SeekOrigin.Begin);
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    progress?.Report(new DownloadProgress { Url = url, ReceivedBytes = received, TotalBytes = total });
                }
                await file.FlushAsync(ct).ConfigureAwait(false);
            }
            // file 已释放：此时可安全删除/移动（FileShare.None 下句柄占用会导致 Delete/Move 失败）。
            // 先校验再落盘替换（顺序不可颠倒，验收常见坑）。
            if (!await _verifier.VerifySha256Async(tempPath, request.ExpectedSha256, ct).ConfigureAwait(false))
            {
                File.Delete(tempPath);
                return Fail(url, PackageFileConventions.Sha256Mismatch);
            }

            File.Move(tempPath, finalPath, overwrite: true);
            progress?.Report(new DownloadProgress { Url = url, ReceivedBytes = received, TotalBytes = total, Completed = true });
            return new DownloadResult { LocalPath = finalPath, Succeeded = true };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (File.Exists(tempPath) && !keepTempOnFailure) File.Delete(tempPath); // 失败清理（状态机 Failed 前置）
            return Fail(url, ex.Message);
        }
    }

    // 本地文件源（LocalDir）：拷贝 + 校验 + 落盘。
    private async Task<DownloadResult> DownloadViaFileAsync(string url, string tempPath, string finalPath, DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var src = url.Substring(PackageFileConventions.FileUriScheme.Length);
        try
        {
            if (!File.Exists(src))
                return Fail(url, PackageFileConventions.LocalSourceMissing);

            File.Copy(src, tempPath, overwrite: true);
            progress?.Report(new DownloadProgress { Url = url, ReceivedBytes = new FileInfo(tempPath).Length, TotalBytes = new FileInfo(tempPath).Length });

            if (!await _verifier.VerifySha256Async(tempPath, request.ExpectedSha256, ct).ConfigureAwait(false))
            {
                File.Delete(tempPath);
                return Fail(url, PackageFileConventions.Sha256Mismatch);
            }

            // 完成 Report 保留字节数（Percent=100）：缺 bytes 会覆盖为 0，破坏进度条保持（X4/P7 步骤 6）。
            // 须在 Move 前取 size（Move 后 tempPath 不复存在）。
            var size = new FileInfo(tempPath).Length;
            File.Move(tempPath, finalPath, overwrite: true);
            progress?.Report(new DownloadProgress { Url = url, ReceivedBytes = size, TotalBytes = size, Completed = true });
            return new DownloadResult { LocalPath = finalPath, Succeeded = true };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            return Fail(url, ex.Message);
        }
    }

    private static DownloadResult Fail(string url, string error)
        => new() { LocalPath = string.Empty, Succeeded = false, Error = error };

    // 从 url 派生安全文件名（防路径注入）；失败回退 "package"。
    private static string DeriveFileName(string url)
    {
        var name = url.Split('/').LastOrDefault() ?? PackageFileConventions.DefaultPackageName;
        name = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_').ToArray());
        return string.IsNullOrEmpty(name) ? PackageFileConventions.DefaultPackageName : name;
    }
}
