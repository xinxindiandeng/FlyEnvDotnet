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
/// 失败清理临时文件（停滞/超时保留 .part：下次可从断点续传）；file:// 源走本地拷贝（LocalDir 自定义源）。
/// 不抛业务异常。
/// </summary>
public sealed class DownloadService : IDownloadService
{
    // 全局并发上限（验收清单）：所有包共享同一信号量（FLY1007 经 SemaphoreSlim）。
    private static readonly SemaphoreSlim GlobalConcurrency = new(3, 3);

    // 单个包的总时限 + "多久没有新数据算停滞"。
    //
    // 只有总时限不够：它以前只挂在 SendAsync 上，流式读循环用的是调用方的 ct，
    // 结果 GitHub 把 1.66GB 的 ollama 传到 192MB 后彻底停住，工厂遍历**挂了 17 分钟**
    // （.part 不再增长、进程也不退出）。所以读循环必须同时观察总时限与停滞计时：
    // 每读到一块就把停滞计时重置一次，60 秒没有任何数据就按失败返回，让遍历继续往下跑。
    private static readonly TimeSpan PerPackageTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    // 传输级重试上限（含首次尝试）。`.part` 保留 + Range 续传，第 2、3 次只补缺口。
    private const int MaxTransportAttempts = 3;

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
    private readonly TimeSpan _perPackageTimeout;
    private readonly TimeSpan _stallTimeout;
    private readonly IReadOnlyList<string> _githubMirrors;
    private readonly Func<string, CancellationToken, Task<string?>> _redirectResolver;

    // 重定向探测：必须禁用自动跳转，才能逐跳看到 Location 并在到达 GitHub 时停下。
    // 不能在既为主下载又带自动跳转的 HttpClient 上做：那样会一路跟到不可达的 GitHub 才报错。
    private static readonly HttpClient RedirectProbeClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(8),
    });
    private const int MaxRedirectHops = 5;
    private static readonly TimeSpan RedirectProbeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>构造下载服务。</summary>
    /// <param name="http">注入 HttpClient。</param>
    /// <param name="verifier">注入校验器。</param>
    public DownloadService(HttpClient http, IDownloadVerifier verifier)
        : this(http, verifier, PerPackageTimeout, StallTimeout, DownloadMirrorConfig.FromEnvironment())
    {
    }

    // 测试用缝：超时按真实值跑一条用例要 30 分钟，不可行；注入短时限才能把
    // "停滞→失败而不是挂死"这条契约钉进门禁。镜像列表同样注入（默认为空=纯直连）。
    // redirectResolver 用于探测"非 GitHub 原始地址重定向到 GitHub"（如 services.gradle.org
    // → github.com），返回链上的 GitHub 地址或 null；测试注入桩避免真实联网。
    internal DownloadService(
        HttpClient http, IDownloadVerifier verifier, TimeSpan perPackageTimeout, TimeSpan stallTimeout,
        IReadOnlyList<string>? githubMirrors = null,
        Func<string, CancellationToken, Task<string?>>? redirectResolver = null)
    {
        _http = http;
        _verifier = verifier;
        _perPackageTimeout = perPackageTimeout;
        _stallTimeout = stallTimeout;
        _githubMirrors = githubMirrors ?? Array.Empty<string>();
        _redirectResolver = redirectResolver ?? ((url, ct) => FollowRedirectsToGitHubAsync(RedirectProbeClient, url, ct));
    }

    /// <inheritdoc />
    public async Task<DownloadResult> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var url = request.Item.Url;
        var destDir = request.DestinationDir;

        // 无哈希又没显式放行：**先失败，不要先下几百 MB**（校验是 MUST，见安全编码 §9）。
        // 以前的语义是 VerifySha256Async(null)=true，也就是"没哈希"与"校验通过"在结果上
        // 完全一样——等于没有校验，只是没人看得出来。
        if (string.IsNullOrWhiteSpace(request.ExpectedSha256) && !request.AllowUnverified)
            return Fail(url, PackageFileConventions.Sha256Missing);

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

            // 候选地址链：原始地址 → 显式备镜像（request.FailoverUrl）→ GitHub 镜像前缀。
            // 显式 FailoverUrl 优先于通用镜像（调用方更清楚该包的正确备用地址）。
            var candidates = BuildCandidates(url, request.FailoverUrl);
            var mayRedirectToGitHub = _githubMirrors.Count > 0
                && string.IsNullOrWhiteSpace(request.FailoverUrl)
                && !DownloadMirrorConfig.IsGitHubUrl(url);
            var result = await DownloadViaHttpAsync(
                    candidates[0], tempPath, finalPath, request, progress, ct,
                    keepTempOnFailure: candidates.Count > 1 || mayRedirectToGitHub)
                .ConfigureAwait(false);
            for (var i = 1; i < candidates.Count && !result.Succeeded && !ct.IsCancellationRequested; i++)
            {
                TraceDebug($"[download] 直连失败，尝试备用地址 {i}: {StripQuery(candidates[i])}");
                result = await DownloadViaHttpAsync(
                        candidates[i], tempPath, finalPath, request, progress, ct,
                        keepTempOnFailure: i < candidates.Count - 1)
                    .ConfigureAwait(false);
            }

            // 原始地址不是 GitHub 但重定向到 GitHub（例如 services.gradle.org → github.com）：
            // 镜像只能在知道最终 GitHub 地址后才生效，否则 BuildCandidates 不会生成镜像候选。
            // 仅在直连失败且显式配置了镜像时探测——"能直连就绝不走镜像"的顺序不变。
            if (!result.Succeeded && !ct.IsCancellationRequested && mayRedirectToGitHub)
            {
                var redirected = await _redirectResolver(url, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(redirected) && DownloadMirrorConfig.IsGitHubUrl(redirected))
                {
                    var mirrorCandidates = DownloadMirrorConfig.Candidates(redirected, _githubMirrors)
                        .Where(c => !candidates.Contains(c, StringComparer.OrdinalIgnoreCase))
                        .ToArray();
                    TraceDebug($"[download] 直连重定向到 GitHub，追加镜像候选 {mirrorCandidates.Length} 个: {StripQuery(redirected)}");
                    for (var i = 0; i < mirrorCandidates.Length && !result.Succeeded && !ct.IsCancellationRequested; i++)
                    {
                        TraceDebug($"[download] 重定向后尝试镜像 {i}: {StripQuery(mirrorCandidates[i])}");
                        result = await DownloadViaHttpAsync(
                                mirrorCandidates[i], tempPath, finalPath, request, progress, ct,
                                keepTempOnFailure: i < mirrorCandidates.Length - 1)
                            .ConfigureAwait(false);
                    }
                }
            }

            return result;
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

    // 已下好文件的校验：通过返回 null，不通过返回失败结果（临时文件已按语义清理）。
    // 两个下载分支（HTTP / file://）共用这一处，避免"改了一边漏了另一边"。
    private async Task<DownloadResult?> CheckHashAsync(string url, string path, DownloadRequest request, CancellationToken ct)
    {
        // 无哈希：只有调用方显式放行才继续。留一条 Warning 而不是静默——
        // 事后要能回答"这台机器上装过哪些没校验过的包"。
        if (string.IsNullOrWhiteSpace(request.ExpectedSha256))
        {
            Serilog.Log.Warning("[download] 源未提供 SHA256，按调用方显式放行未校验下载：{Url}", StripQuery(url));
            return null;
        }

        if (await _verifier.VerifySha256Async(path, request.ExpectedSha256, ct).ConfigureAwait(false))
            return null;

        // 用 TryDelete：删不掉也要报"哈希不符"这个真正的语义，而不是变成"删除失败"。
        TryDelete(path);
        return Fail(url, PackageFileConventions.Sha256Mismatch);
    }

    // HTTP 流式下载（含断点续传 + 校验 + 落盘），失败清理。
    // keepTempOnFailure=true 时普通失败保留 .part（供 failover 备镜像续传）。
    // 停滞/超时无论该参数如何都保留（那是可续传的进度，不是残骸）。
    //
    // 传输级重试：连接被中途掐断时，异常可能是 IOException/HttpRequestException，
    // 也可能**一声不响地少给一段**（流直接 EOF，没有异常）。不重试的代价实测过：
    // MariaDB 13.2.1 在 3.4MB 处被掐 → 只得到「SHA256 校验失败」→ 删 .part 重头再来；
    // MongoDB 9.0.9（949MB）同样卡在 0 字节。`.part` 每次都保留，重试自动走 Range
    // 续传，不会把已下好的部分再下一次。
    private async Task<DownloadResult> DownloadViaHttpAsync(string url, string tempPath, string finalPath, DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct, bool keepTempOnFailure)
    {
        for (var attempt = 1; ; attempt++)
        {
            var mayRetry = attempt < MaxTransportAttempts;
            var result = await DownloadAttemptAsync(url, tempPath, finalPath, request, progress, ct, keepTempOnFailure, mayRetry).ConfigureAwait(false);
            if (result is not null)
                return result;
            TraceDebug($"[download] 传输中断，第 {attempt} 次续传重试：{StripQuery(url)}");
        }
    }

    // 单次尝试：null = 可重试的传输失败（调用方续传重试），否则就是终态结果。
    private async Task<DownloadResult?> DownloadAttemptAsync(string url, string tempPath, string finalPath, DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct, bool keepTempOnFailure, bool mayRetry)
    {
        var existing = File.Exists(tempPath) ? new FileInfo(tempPath).Length : 0; // ResumeState 核对

        // 两个 watchdog 的令牌要在 catch 里能判断"是谁到期的"，所以声明在 try 之外
        // （using 声明若写在 try 块内，作用域到块末尾就结束，catch 看不到）。
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_perPackageTimeout);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(_stallTimeout);
        using var body = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token, stall.Token);
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0)
                msg.Headers.Range = new RangeHeaderValue(existing, null); // 断点续传

            using var response = await _http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, body.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
                return Fail(url, string.Format(PackageFileConventions.HttpErrorFormat, (int)response.StatusCode));

            // 服务器忽略 Range、回了 200 全量内容：必须从头重写。
            // 否则会把新内容追加到旧残骸后面 → 哈希必然不符（还白白下了全量）。
            if (existing > 0 && response.StatusCode == HttpStatusCode.OK)
                existing = 0;

            var remaining = response.Content.Headers.ContentLength ?? -1;
            var total = existing > 0 && remaining > 0 ? existing + remaining : remaining;

            long received = existing;
            await using (var content = await response.Content.ReadAsStreamAsync(body.Token).ConfigureAwait(false))
            await using (var file = new FileStream(tempPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                // 截到续传点：200 重写时截掉旧残骸；206 时防止旧 .part 比新内容更长留下尾巴。
                file.SetLength(existing);
                file.Seek(existing, SeekOrigin.Begin);
                var buffer = new byte[81920];
                int read;
                while (true)
                {
                    // 每读到一块就重置停滞计时；读之前也要重置，避免把上一次的计时带进来。
                    stall.CancelAfter(_stallTimeout);
                    read = await content.ReadAsync(buffer, body.Token).ConfigureAwait(false);
                    if (read <= 0)
                        break;
                    await file.WriteAsync(buffer.AsMemory(0, read), body.Token).ConfigureAwait(false);
                    received += read;
                    progress?.Report(new DownloadProgress { Url = url, ReceivedBytes = received, TotalBytes = total });
                }
                await file.FlushAsync(body.Token).ConfigureAwait(false);
            }
            // file 已释放：此时可安全删除/移动（FileShare.None 下句柄占用会导致 Delete/Move 失败）。
            // 连接提前结束（服务器/代理关流，读完却没有异常）：实到字节少于声明长度。
            // 这时不能进校验——只会得到「SHA256 校验失败」并删掉 .part，把进度白扔；
            // 保留 .part 交给上层续传重试才是对的。
            if (total > 0 && received < total)
            {
                if (mayRetry)
                    return null;
                return Fail(url, string.Format(PackageFileConventions.DownloadIncomplete, received, total));
            }

            // 先校验再落盘替换（顺序不可颠倒，验收常见坑）。
            if (await CheckHashAsync(url, tempPath, request, ct).ConfigureAwait(false) is { } hashFailure)
                return hashFailure;

            File.Move(tempPath, finalPath, overwrite: true);
            progress?.Report(new DownloadProgress { Url = url, ReceivedBytes = received, TotalBytes = total, Completed = true });
            return new DownloadResult { LocalPath = finalPath, Succeeded = true };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 总时限/停滞计时到期：按"下载失败"返回而不是向上抛，否则会取消整批遍历。
            // .part 一律保留（failover 要用它续传；没有 failover 时下一次调用也能从断点续传）。
            // 删掉等于把已下好的几百 MB 白扔——ollama 那次挂起就留下了 192MB 的进度。
            return Fail(url, stall.IsCancellationRequested
                ? string.Format(PackageFileConventions.DownloadStalled, (int)_stallTimeout.TotalSeconds)
                : string.Format(PackageFileConventions.DownloadTimeout, _perPackageTimeout.TotalMinutes));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            // 传输层断流（连接重置/提前关闭）：.part 一律原样保留——额度还在就交给上层续传，
            // 额度用尽也留着种子（下次调用/换镜像从断点补），不能把已下的几百 MB 白扔。
            return mayRetry ? null : Fail(url, ex.Message);
        }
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

            if (await CheckHashAsync(url, tempPath, request, ct).ConfigureAwait(false) is { } hashFailure)
                return hashFailure;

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

    // 逐跳跟随重定向，直到到达 GitHub 托管地址（返回该地址）或链结束/出错（返回 null）。
    // 为什么到 GitHub 就停下：后续跳（如 GitHub → objects.githubusercontent.com）需要访问
    // 直连不通的主机，探下去只会超时；镜像只需要 github.com 上的发布物地址即可改写。
    // 传入的 client 必须禁用自动跳转（AllowAutoRedirect=false），否则 Location 不可见。
    internal static async Task<string?> FollowRedirectsToGitHubAsync(HttpClient client, string url, CancellationToken ct)
    {
        var current = url;
        try
        {
            for (var hop = 0; hop < MaxRedirectHops; hop++)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(RedirectProbeTimeout);
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                using var response = await client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);

                var location = response.Headers.Location;
                if (location is null || (int)response.StatusCode is < 300 or >= 400)
                    return null;

                var next = location.IsAbsoluteUri ? location : new Uri(new Uri(current), location);
                current = next.AbsoluteUri;
                if (DownloadMirrorConfig.IsGitHubUrl(current))
                    return current;
            }

            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or UriFormatException)
        {
            return null;
        }
    }

    // 候选地址链：原始地址 → 显式备镜像 → GitHub 镜像前缀（后者仅显式配置时出现）。
    private IReadOnlyList<string> BuildCandidates(string url, string? failoverUrl)
    {
        var list = new List<string> { url };
        if (!string.IsNullOrWhiteSpace(failoverUrl))
            list.Add(failoverUrl);
        else
            list.AddRange(DownloadMirrorConfig.Candidates(url, _githubMirrors));

        // 去重（同一地址被显式配置与镜像同时命中时不多下一遍）。
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // 日志里不打印完整查询串（签名参数可能含密钥），只保留主机+路径。
    private static string StripQuery(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Path) : url;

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

    // 预编译方式：仅 DEBUG 构建编译（Release 调用点被编译器剔除，零运行时开销）。
    [System.Diagnostics.Conditional("DEBUG")]
    private static void TraceDebug(string message) => Serilog.Log.Debug("{Msg}", message);
}
