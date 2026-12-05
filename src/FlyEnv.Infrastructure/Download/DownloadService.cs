using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Concurrency;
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

    // 同一目标文件的串行化。**为什么全局闸门不够**：GlobalConcurrency 限的是"同时下载几个"，
    // 不限"同一个文件"——商店遍历的流水线（测本批的同时预取下一批）里，若两批引用同一个 URL
    // （同名版本包、或两个模块共用同一个发布物），两条流会各自打开同一个 `.part`
    // （FileShare.None），后到的必然抛
    // "The process cannot access the file ... because it is being used by another process"。
    // 这个缺陷是在跑商店全量遍历时真实撞出来的，不是理论担忧。
    // 键是最终文件全路径：不同 URL → 不同文件 → 互不阻塞，并发性不受影响。
    // 字典规模上界是"商店里不同 URL 的数量"（几十个），不是请求次数，故不需要回收。
    private static readonly KeyedLock TargetFileLocks = new();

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

        // 顺序不可颠倒：**先拿文件锁，再拿全局闸门**。
        // 反过来的话，A 持全局闸门等文件锁、B 持文件锁等全局闸门 → 死锁。
        using var targetLock = await TargetFileLocks.AcquireAsync(finalPath, ct).ConfigureAwait(false);

        // 命中已下载好的成品：预取与安装复用同一文件，或两个模块共用同一发布物。
        // 只在**有期望哈希且校验通过**时复用——没有哈希就无法区分"上次下完的"与
        // "上次断掉的残骸"，那种情况下重新下载比信任一个来历不明的文件更安全。
        var reused = await TryReuseExistingAsync(finalPath, request, progress, url, ct).ConfigureAwait(false);
        if (reused is not null)
            return reused;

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

    // 已下载成品的复用判定：能复用就返回结果，不能复用返回 null（交给正常下载）。
    // 预取→安装、以及两个模块共用同一发布物，都靠这里把"再下一遍"降为一次哈希计算。
    private async Task<DownloadResult?> TryReuseExistingAsync(
        string finalPath, DownloadRequest request, IProgress<DownloadProgress>? progress, string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ExpectedSha256) || !File.Exists(finalPath))
            return null;

        // 校验失败说明这个文件不是我们要的（残缺/被替换），走正常下载覆盖它。
        if (!await _verifier.VerifySha256Async(finalPath, request.ExpectedSha256, ct).ConfigureAwait(false))
            return null;

        var size = new FileInfo(finalPath).Length;
        progress?.Report(new DownloadProgress { Url = url, ReceivedBytes = size, TotalBytes = size, Completed = true });
        return new DownloadResult { LocalPath = finalPath, Succeeded = true };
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
                // 用 TryDelete：删不掉也要报"哈希不符"这个真正的语义，而不是变成"删除失败"。
                TryDelete(tempPath);
                return Fail(url, PackageFileConventions.Sha256Mismatch);
            }

            File.Move(tempPath, finalPath, overwrite: true);
            progress?.Report(new DownloadProgress { Url = url, ReceivedBytes = received, TotalBytes = total, Completed = true });
            return new DownloadResult { LocalPath = finalPath, Succeeded = true };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // 失败清理（状态机 Failed 前置）。**必须尽力而为**：清理本身也会失败——
            // 典型是另一个流还持有同一个 `.part`（没有按文件串行时），此时 File.Delete 抛
            // IOException 会把真正的错误盖成"文件被占用"，让人误判故障原因（真实发生过）。
            // 本方法的契约是"不抛业务异常"，所以这里吞掉清理失败，保留原始错误。
            if (!keepTempOnFailure)
                TryDelete(tempPath);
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
                // 用 TryDelete：删不掉也要报"哈希不符"这个真正的语义，而不是变成"删除失败"。
                TryDelete(tempPath);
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
            TryDelete(tempPath); // 同理：清理失败不能盖掉原始错误
            return Fail(url, ex.Message);
        }
    }

    // 尽力删除：不存在/被占用/无权限都不算错——调用点都是失败路径，原始错误更重要。
    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { /* 被其它句柄占用：留着，下次启动会续传或覆盖 */ }
        catch (UnauthorizedAccessException) { /* 只读/权限不足：同上 */ }
    }

    private static DownloadResult Fail(string url, string error)
        => new() { LocalPath = string.Empty, Succeeded = false, Error = error };

    // 从 url 派生安全文件名（防路径注入）；失败回退 "package"。
    //
    // **为什么名字里要带 URL 的短哈希**：只取最后一段的话，不同 URL 很可能同名——
    // GitHub Releases 里 `.../v1.0/windows-x64.zip` 与 `.../v2.0/windows-x64.zip`
    // 的 basename 完全一样，后下载的会覆盖先下载的（install 出来的其实是错版本）；
    // 并发下载时更直接：两者抢同一个 `.part`（FileShare.None）→
    // "The process cannot access the file ... because it is being used by another process"。
    // 这个缺陷是在写商店全量遍历（并发安装）时被真实触发的，不是理论担忧。
    // 拼哈希而不是改用 GUID：同一 URL 反复下载要能命中同一个文件名，
    // 否则断点续传（.part）与"预取后复用"都会失效。
    //
    // internal 而非 private：落盘文件名是**可观测契约**，测试要按同一条规则推导路径。
    // 硬编码 "pkg.zip" 的写法在加哈希后全部假红过，代价比多开一个内部成员大。
    internal static string DeriveFileName(string url)
    {
        var name = url.Split('/').LastOrDefault() ?? PackageFileConventions.DefaultPackageName;
        name = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_').ToArray());
        if (string.IsNullOrEmpty(name))
            name = PackageFileConventions.DefaultPackageName;

        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)))[..8]
            .ToLowerInvariant();

        // 哈希插在扩展名之前，保留扩展名（"nginx.zip" → "nginx-3f2a1b7c.zip"），
        // 这样按 *.zip 匹配的既有逻辑仍然有效。
        var dot = name.LastIndexOf('.');
        return dot > 0
            ? string.Concat(name.AsSpan(0, dot), "-", hash, name.AsSpan(dot))
            : string.Concat(name, "-", hash);
    }
}
