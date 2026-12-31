using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure;
using FlyEnv.Infrastructure.Download;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 断点续传传输层测试（P7 步骤 1 / P1 验收 4）。
/// 覆盖：Range 头正确、206 续传字节数、校验失败清理、并发闸饱和(3)、
/// file:// 本地源、HTTP 非 2xx 失败不落盘。真实 FileStream 落盘 + 可控 HttpMessageHandler。
/// </summary>
public sealed class DownloadServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly StringBuilder _requests = new(); // 记录已发请求（Range 头断言）。

    public DownloadServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "dl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // 全量包内容（真实字节，用于续传偏移与校验）。
    private static byte[] AllData()
    {
        var data = new byte[1024];
        for (var i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);
        return data;
    }

    // 落盘文件名带 URL 短哈希（见 DownloadService.DeriveFileName 注释），
    // 所以这里必须按同一条规则推导，不能硬编码 "pkg.zip"：
    // 硬编码会让"预置 .part / 读成品"指向服务根本不会用的路径，
    // 表现为"续传没发 Range 头""成品不存在"这类假红（加哈希时真实发生过 4 条）。
    private const string PrimaryUrl = "http://mirror/pkg.zip";
    private const string BackupUrl = "http://backup/pkg.zip";
    private static string Name => DownloadService.DeriveFileName(PrimaryUrl);
    private string TempPath => Path.Combine(_dir, Name + PackageFileConventions.PartTempSuffix);
    private string FinalPath => Path.Combine(_dir, Name);

    // allowUnverified 默认 true：这些用例测的是传输（Range/续传/清理），哈希路径另有专门用例。
    private DownloadRequest Request(string url, string? sha = null, string? failover = null, bool allowUnverified = true)
        => new()
        {
            Item = new OnlineVersionItem { Url = url, Version = "1.0", SourceId = "test" },
            DestinationDir = _dir,
            ExpectedSha256 = sha,
            FailoverUrl = failover,
            AllowUnverified = allowUnverified,
        };

    // 异步可控 handler：支持并发闸测试（SendAsync 真实异步 + 活动计数）。
    private sealed class AsyncStubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _respond;
        public AsyncStubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => _respond(request);
    }

    // 校验桩：返回预设结果（成功/失败路径可控）。
    private sealed class StubVerifier : IDownloadVerifier
    {
        public bool Result { get; set; } = true;
        public string ComputeSha256(Stream stream) => "stub";
        public Task<bool> VerifySha256Async(string filePath, string? expected, CancellationToken ct)
            => Task.FromResult(Result);
        public bool VerifyManifestSignature(PackageManifest? manifest, string? publicKeyBase64) => Result;
    }

    private static DownloadService Service(HttpMessageHandler handler, IDownloadVerifier verifier)
        => new(new HttpClient(handler), verifier);

    // 记录请求并追加内容（200 全量 / 206 续传），用于 Range 头断言。
    private HttpMessageHandler Handler(int status, byte[] body, long? rangeFrom)
        => new StubHandler(req =>
        {
            _requests.AppendLine(status + "|" + req.Headers.Range?.ToString());
            var content = new ByteArrayContent(body);
            var resp = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = content,
            };
            if (rangeFrom.HasValue)
            {
                resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(
                    rangeFrom.Value, rangeFrom.Value + body.Length - 1, rangeFrom.Value + body.Length);
            }
            return resp;
        });

    // ---------------- Range 头 / 206 续传 ----------------

    [Fact]
    public async Task Resume_WithPartFile_Should_SendRangeHeader_And_Append_Then_Verify_And_Finalize()
    {
        var data = AllData();
        const int prefix = 400; // 已下载 400 字节，从 400 续传。
        File.WriteAllBytes(TempPath, data[..prefix]);
        var handler = Handler(206, data[prefix..], prefix);
        var service = Service(handler, new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        _requests.ToString().Should().Contain("206|bytes=400-"); // Range 头从断点起始
        File.ReadAllBytes(FinalPath).Should().Equal(data);      // 续传拼接 = 全量
        File.Exists(TempPath).Should().BeFalse();                // .part 已转正
    }

    [Fact]
    public async Task FreshDownload_NoPartFile_Should_Not_SendRange_And_Complete()
    {
        var data = AllData();
        var service = Service(Handler(200, data, null), new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        _requests.ToString().Should().Contain("200|");           // 无 Range 头（全量）
        File.ReadAllBytes(FinalPath).Should().Equal(data);
    }

    // ---------------- 校验失败清理 ----------------

    [Fact]
    public async Task Sha256Mismatch_Should_ReturnFailed_And_DeleteTemp_KeepNoFinal()
    {
        var data = AllData();
        var service = Service(Handler(200, data, null), new StubVerifier { Result = false });

        var result = await service.DownloadAsync(Request(PrimaryUrl, "deadbeef"), null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Be(PackageFileConventions.Sha256Mismatch);
        File.Exists(TempPath).Should().BeFalse(); // 校验失败清理 temp
        File.Exists(FinalPath).Should().BeFalse(); // 不落 final
    }

    // ---------------- 无哈希策略（安全编码 §9：不得静默跳过校验） ----------------

    [Fact]
    public async Task NoExpectedSha_WithoutOptIn_Should_Fail_Before_AnyRequest()
    {
        var called = 0;
        var service = Service(new StubHandler(_ => { called++; return new HttpResponseMessage(HttpStatusCode.OK); }),
            new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl, allowUnverified: false), null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Be(PackageFileConventions.Sha256Missing);
        called.Should().Be(0, "没有哈希应当在发请求前就失败，而不是下完几百 MB 才报错");
        File.Exists(FinalPath).Should().BeFalse();
    }

    [Fact]
    public async Task NoExpectedSha_WithExplicitOptIn_Should_Still_Download()
    {
        var data = AllData();
        var service = Service(Handler(200, data, null), new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl, allowUnverified: true), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue("源确实没有哈希时由调用点显式放行，不能把商店安装一起打死");
        File.ReadAllBytes(FinalPath).Should().Equal(data);
    }

    // ---------------- 非 2xx 失败 ----------------

    [Fact]
    public async Task HttpServerError_Should_ReturnFailed_Without_TempOrFinal()
    {
        var service = Service(Handler(404, Array.Empty<byte>(), null), new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Should().Contain("404");
        File.Exists(TempPath).Should().BeFalse();
        File.Exists(FinalPath).Should().BeFalse();
    }

    // ---------------- 并发闸（全局 3） ----------------

    [Fact]
    public async Task GlobalConcurrency_Should_Saturate_AtThree()
    {
        var data = new byte[64];
        var active = 0;
        var peak = 0;
        // 异步 handler：进入时递增活动数 + 记录峰值，延迟后返回，模拟慢下载。
        var handler = new AsyncStubHandler(async _ =>
        {
            var now = Interlocked.Increment(ref active);
            Interlocked.Exchange(ref peak, Math.Max(Volatile.Read(ref peak), now));
            await Task.Delay(60);
            Interlocked.Decrement(ref active);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        });
        var service = Service(handler, new StubVerifier { Result = true });

        var tasks = Enumerable.Range(0, 6)
            .Select(i => service.DownloadAsync(Request($"http://mirror/pkg{i}.zip"), null, CancellationToken.None))
            .ToArray();
        await Task.WhenAll(tasks);

        tasks.Should().OnlyContain(t => t.Result.Succeeded);
        peak.Should().BeLessThanOrEqualTo(3); // 全局并发闸限制 3
    }

    // ---------------- 同一 URL 并发（流水线预取与安装重叠） ----------------

    [Fact]
    public async Task SameUrl_Concurrent_Should_Serialize_And_ReuseResult()
    {
        // 真实形态：商店遍历的流水线里"测本批"与"预取下一批"会同时要同一个 URL
        // （同名版本包，或两个模块共用同一个发布物）。两条流各自打开同一个 .part
        // （FileShare.None），若没有"按目标文件串行"，后到的那条必然抛
        // "The process cannot access the file ... because it is being used by another process"。
        //
        // 延迟 80ms 是刻意的：不制造重叠窗口的话，两次下载可能天然错开，
        // 这条用例就会变成"看运气通过"，起不到门禁作用（第一版就吃了这个亏）。
        var data = AllData();
        var served = 0;
        var handler = new AsyncStubHandler(async _ =>
        {
            Interlocked.Increment(ref served);
            await Task.Delay(80);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        });
        var service = Service(handler, new StubVerifier { Result = true });

        var tasks = Enumerable.Range(0, 4)
            .Select(_ => service.DownloadAsync(Request(PrimaryUrl, "deadbeef"), null, CancellationToken.None))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        results.Should().OnlyContain(r => r.Succeeded, string.Join("; ", results.Select(r => r.Error)));
        File.ReadAllBytes(FinalPath).Should().Equal(data);
        // 串行 + 成品复用：只有第一个真的走网络，其余命中已校验过的成品。
        Volatile.Read(ref served).Should().Be(1);
    }

    // ---------------- file:// 本地源 ----------------

    [Fact]
    public async Task FileSource_Should_Copy_Verify_And_Finalize()
    {
        var data = AllData();
        var srcDir = Path.Combine(_dir, "source");
        Directory.CreateDirectory(srcDir);
        var src = Path.Combine(srcDir, "src-pkg.zip");
        File.WriteAllBytes(src, data);
        var service = Service(new StubHandler(_ => throw new InvalidOperationException("不应走 HTTP")), new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PackageFileConventions.FileUriScheme + src), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        // 源文件名 src-pkg.zip，落盘路径可由返回的 LocalPath 断言（不同于 HTTP 场景的固定 pkg.zip）。
        File.ReadAllBytes(result.LocalPath).Should().Equal(data);
    }

    [Fact]
    public async Task FileSource_Missing_Should_ReturnFailed()
    {
        var service = Service(new StubHandler(_ => throw new InvalidOperationException()), new StubVerifier());

        var result = await service.DownloadAsync(
            Request(PackageFileConventions.FileUriScheme + Path.Combine(_dir, "nope.zip")), null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Be(PackageFileConventions.LocalSourceMissing);
    }

    // ---------------- 镜像 failover（P7 步骤 2） ----------------

    // 顺序响应 handler：按请求次序返回响应，并记录已请求的 URL。
    private sealed class SequentialHandler : HttpMessageHandler
    {
        private readonly (HttpStatusCode status, byte[] body)[] _responses;
        private readonly List<string> _urls = new();
        private int _index;
        public SequentialHandler(params (HttpStatusCode status, byte[] body)[] responses) => _responses = responses;
        public IReadOnlyList<string> Urls => _urls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            _urls.Add(request.RequestUri!.ToString());
            var (status, body) = _responses[Math.Min(_index++, _responses.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }

    // 主镜像 5xx 失败 → 自动切备镜像成功。
    [Fact]
    public async Task PrimaryFails_Should_FailoverToBackup_And_Succeed()
    {
        var data = AllData();
        var handler = new SequentialHandler(
            (HttpStatusCode.InternalServerError, Array.Empty<byte>()),
            (HttpStatusCode.OK, data));
        var service = Service(handler, new StubVerifier { Result = true });

        var result = await service.DownloadAsync(
            Request(PrimaryUrl, failover: BackupUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        handler.Urls.Should().Equal("http://mirror/pkg.zip", "http://backup/pkg.zip"); // 主失败后切备
        File.ReadAllBytes(FinalPath).Should().Equal(data);
    }

    // 主备镜像均失败 → Failed，不落盘。
    [Fact]
    public async Task PrimaryAndBackup_Fail_Should_ReturnFailed()
    {
        var handler = new SequentialHandler(
            (HttpStatusCode.BadGateway, Array.Empty<byte>()),
            (HttpStatusCode.ServiceUnavailable, Array.Empty<byte>()));
        var service = Service(handler, new StubVerifier());

        var result = await service.DownloadAsync(
            Request(PrimaryUrl, failover: BackupUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        handler.Urls.Should().HaveCount(2); // 主备均尝试
        File.Exists(FinalPath).Should().BeFalse();
        File.Exists(TempPath).Should().BeFalse(); // 最终失败清理 .part
    }

    // 主镜像中断遗留 .part → 备镜像复用同一 temp 续传拼接为全量。
    [Fact]
    public async Task Failover_Should_Resume_FromPrimaryLeftPart()
    {
        var data = AllData();
        const int prefix = 256; // 主镜像已下载一半
        File.WriteAllBytes(TempPath, data[..prefix]);
        var handler = new AsyncStubHandler(async req =>
        {
            if (req.RequestUri!.Host == "mirror")
                throw new HttpRequestException("网络中断"); // 主镜像中断
            // 备镜像尊重 Range：回 206 + 剩余段（这才是"续传"的真实形态）。
            var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(data[prefix..]),
            };
            resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(prefix, data.Length - 1, data.Length);
            return resp;
        });
        var service = Service(handler, new StubVerifier { Result = true });

        var result = await service.DownloadAsync(
            Request(PrimaryUrl, failover: BackupUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.ReadAllBytes(FinalPath).Should().Equal(data); // 主镜像残留 .part + 备镜像续传 = 全量
    }

    // 服务器忽略 Range 回 200：必须从头重写。旧实现会把全量追加到残骸后面 → 哈希必错。
    [Fact]
    public async Task ServerIgnoresRange_Returns200_Should_RestartFromZero()
    {
        var data = AllData();
        File.WriteAllBytes(TempPath, new byte[256]); // 旧残骸（不是 data 的前缀）
        var handler = Handler(200, data, null);
        var service = Service(handler, new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.ReadAllBytes(FinalPath).Should().Equal(data); // 残骸被截掉，不是「残骸 + 全量」
    }

    // ---------------- 停滞 / 总时限 ----------------

    // 连接提前结束（实到字节 < Content-Length）：旧实现直接进校验 → 报「SHA256 校验失败」
    // 并删掉 .part，等于把已下好的部分白扔（实测 MariaDB 13.2.1 卡在 3.4MB、MongoDB 卡在 0 字节）。
    // 正确行为：保留 .part，带 Range 续传重试。
    [Fact(DisplayName = "连接提前结束 → 保留 .part 续传重试，而不是报哈希不符")]
    public async Task TruncatedResponse_Should_Resume_And_Retry()
    {
        var data = AllData();
        const int prefix = 400;
        var calls = 0;
        var handler = new StubHandler(req =>
        {
            calls++;
            _requests.AppendLine("try" + calls + "|" + req.Headers.Range);
            if (calls == 1)
            {
                // 声明 1024 却只给 400：流直接 EOF，没有任何异常。
                var truncated = new ByteArrayContent(data[..prefix]);
                truncated.Headers.ContentLength = data.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = truncated };
            }

            var rest = new ByteArrayContent(data[prefix..]);
            var resp = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = rest };
            resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(prefix, data.Length - 1, data.Length);
            return resp;
        });
        var service = Service(handler, new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error);
        calls.Should().Be(2);
        File.ReadAllBytes(FinalPath).Should().Equal(data);
        _requests.ToString().Should().Contain("bytes=" + prefix + "-", "重试必须续传，不能从头再下");
    }

    // 断流也可能以**异常**形式出现（连接被重置 vs 流直接 EOF）：同样保留 .part 并续传，
    // 而不是让整条下载垮成一次失败。第二次请求必须带 Range 从断点补缺口。
    [Fact(DisplayName = "传输中途抛异常 → 保留 .part 并续传")]
    public async Task TransportException_Should_Resume_FromPart()
    {
        var data = AllData();
        const int prefix = 400;
        var calls = 0;
        var handler = new StubHandler(req =>
        {
            calls++;
            _requests.AppendLine("ex" + calls + "|" + req.Headers.Range);
            if (calls == 1)
            {
                // 声明 1024，先给 400，再抛 IOException（读循环中途断掉）。
                var broken = new StreamContent(new FailingStream(data[..prefix]));
                broken.Headers.ContentLength = data.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = broken };
            }

            var rest = new ByteArrayContent(data[prefix..]);
            var resp = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = rest };
            resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(prefix, data.Length - 1, data.Length);
            return resp;
        });
        var service = Service(handler, new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error);
        calls.Should().Be(2);
        File.ReadAllBytes(FinalPath).Should().Equal(data);
        _requests.ToString().Should().Contain("bytes=" + prefix + "-", "异常重试同样要续传");
    }

    // 异常重试用尽仍是传输层失败 → 失败但 .part 必须留着。
    // 旧实现在最后一次性异常落进通用清理分支（keepTempOnFailure=false）把进度删了，
    // 与"已下字节留作续传种子"的约定相反。
    [Fact(DisplayName = "异常重试用尽 → 失败但保留 .part")]
    public async Task TransportException_ExhaustsRetries_Should_KeepPart()
    {
        var data = AllData();
        const int prefix = 400;
        var calls = 0;
        var handler = new StubHandler(_ =>
        {
            calls++;
            if (calls == 1)
            {
                // 首次：先给 400 字节再断流，留下真实进度。
                var broken = new StreamContent(new FailingStream(data[..prefix]));
                broken.Headers.ContentLength = data.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = broken };
            }
            throw new HttpRequestException("连接被重置");
        });
        var service = Service(handler, new StubVerifier());

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Be("连接被重置");
        calls.Should().Be(3);
        File.Exists(TempPath).Should().BeTrue("传输层失败也要留续传种子");
        new FileInfo(TempPath).Length.Should().Be(prefix);
        File.Exists(FinalPath).Should().BeFalse();
    }

    // 重试用尽仍不完整 → 终态失败，且 .part 必须留着（保留已下字节，下次/换镜像可续传）。
    // 这条钉住"用尽后报下载未完成，而不是退化成 SHA256 校验失败并删掉进度"。
    [Fact(DisplayName = "重试用尽仍不完整 → DownloadIncomplete 且保留 .part")]
    public async Task TruncatedResponse_ExhaustsRetries_Should_FailIncomplete_KeepPart()
    {
        var data = AllData();
        const int prefix = 400;
        var calls = 0;
        // 每次都声明 1024 只给 400（服务器不认 Range，回 200 全量）。
        var handler = new StubHandler(_ =>
        {
            calls++;
            var truncated = new ByteArrayContent(data[..prefix]);
            truncated.Headers.ContentLength = data.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = truncated };
        });
        var service = Service(handler, new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Be(string.Format(PackageFileConventions.DownloadIncomplete, prefix, data.Length));
        calls.Should().Be(3, "传输重试上限是 3 次（含首次），不能无限重试");
        File.Exists(TempPath).Should().BeTrue("已下字节要留作续传种子");
        new FileInfo(TempPath).Length.Should().Be(prefix);
        File.Exists(FinalPath).Should().BeFalse();
    }

    // 非 2xx 是确定性失败：不应消耗传输重试预算（否则 404 会被平白请求 3 次）。
    [Fact(DisplayName = "HTTP 非 2xx → 不重试（只请求一次）")]
    public async Task ServerError_Should_NotBeRetried()
    {
        var calls = 0;
        var handler = new StubHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new ByteArrayContent(Array.Empty<byte>()),
            };
        });
        var service = Service(handler, new StubVerifier());

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Contain("503");
        calls.Should().Be(1);
        File.Exists(TempPath).Should().BeFalse();
    }

    // 续传时进度必须是累计值（起点 = 已有 .part 长度），否则进度条会从 0 跳回去。
    [Fact(DisplayName = "续传进度按累计字节上报（不从 0 重来）")]
    public async Task ResumeProgress_Should_ReportCumulativeBytes()
    {
        var data = AllData();
        const int prefix = 400;
        File.WriteAllBytes(TempPath, data[..prefix]);
        var progress = new SyncProgress();
        var service = Service(Handler(206, data[prefix..], prefix), new StubVerifier { Result = true });

        var result = await service.DownloadAsync(Request(PrimaryUrl), progress, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error);
        progress.Items.Should().NotBeEmpty();
        progress.Items.Should().OnlyContain(p => p.ReceivedBytes >= prefix);
        progress.Items[^1].ReceivedBytes.Should().Be(data.Length);
        progress.Items[^1].TotalBytes.Should().Be(data.Length);
        progress.Items[^1].Completed.Should().BeTrue();
    }

    // 同步收集进度（Progress<T> 在无同步上下文时会异步投递，断言会跑在回调前面）。
    private sealed class SyncProgress : IProgress<DownloadProgress>
    {
        public List<DownloadProgress> Items { get; } = new();
        public void Report(DownloadProgress value) => Items.Add(value);
    }

    private static DownloadService ServiceWithTimeouts(
        HttpMessageHandler handler, IDownloadVerifier verifier, TimeSpan perPackage, TimeSpan stall)
        => new(new HttpClient(handler), verifier, perPackage, stall);

    private static HttpMessageHandler StreamHandler(TimeSpan chunkDelay)
        => new AsyncStubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new SlowStream(chunkDelay)),
        }));

    // 回归：GitHub 把 1.66GB 的 ollama 传到 192MB 后不再发包，读循环只挂调用方 ct，
    // 遍历挂了 17 分钟。停滞计时必须在"两条 Read 之间"兜住它，且按失败返回让遍历继续。
    [Fact]
    public async Task StalledStream_Should_FailWithStalledMessage_NotHang()
    {
        var service = ServiceWithTimeouts(
            StreamHandler(TimeSpan.FromSeconds(10)), new StubVerifier(),
            perPackage: TimeSpan.FromMinutes(10), stall: TimeSpan.FromSeconds(1));

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(20)); // 兜底：真挂住也会红，而不是卡死整条用例集

        result.Succeeded.Should().BeFalse();
        result.Error.Should().Be(string.Format(PackageFileConventions.DownloadStalled, 1));
        File.Exists(TempPath).Should().BeTrue();  // .part 保留：下次从断点续传，不白扔已下载的字节
        File.Exists(FinalPath).Should().BeFalse();
    }

    // 慢但不停：停滞计时被每块重置，只有总时限能收口这条流。
    [Fact]
    public async Task SlowTrickle_Should_StopAtTotalDeadline()
    {
        var service = ServiceWithTimeouts(
            StreamHandler(TimeSpan.FromMilliseconds(100)), new StubVerifier(),
            perPackage: TimeSpan.FromSeconds(1), stall: TimeSpan.FromSeconds(30));

        var result = await service.DownloadAsync(Request(PrimaryUrl), null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(20));

        result.Succeeded.Should().BeFalse();
        result.Error!.Should().Contain("下载超时");
        File.Exists(TempPath).Should().BeTrue(); // 同上：保留续传种子
    }

    // 调用方取消必须继续向上抛：两个新 catch 若把 OperationCanceledException 一律转成
    // "失败"，用户点取消后遍历会继续跑完剩下的包。
    [Fact]
    public async Task CallerCancellation_Should_Propagate()
    {
        var service = ServiceWithTimeouts(
            StreamHandler(TimeSpan.FromMinutes(5)), new StubVerifier(),
            perPackage: TimeSpan.FromMinutes(10), stall: TimeSpan.FromMinutes(10));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var act = () => service.DownloadAsync(Request(PrimaryUrl), null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(FinalPath).Should().BeFalse();
    }

    // 先给一段真实字节、再抛 IOException 的内容流：模拟"传到一半连接被重置"。
    private sealed class FailingStream(byte[] prefix) : Stream
    {
        private int _pos;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Yield(); // 让出线程：走真实的异步读路径，而不是同步完成
            if (_pos < prefix.Length)
            {
                var n = Math.Min(buffer.Length, prefix.Length - _pos);
                prefix.AsMemory(_pos, n).CopyTo(buffer);
                _pos += n;
                return n;
            }
            throw new IOException("连接被重置");
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // 永不自然结束的慢速内容流：ReadAsync 按 ct 阻塞，模拟"连接还在但不再发数据"。
    private sealed class SlowStream(TimeSpan chunkDelay) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(chunkDelay, ct).ConfigureAwait(false);
            buffer.Span[0] = 0x2A;
            return 1;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}