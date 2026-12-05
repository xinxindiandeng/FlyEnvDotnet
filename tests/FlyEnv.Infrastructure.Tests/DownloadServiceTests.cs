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

    private DownloadRequest Request(string url, string? sha = null, string? failover = null)
        => new()
        {
            Item = new OnlineVersionItem { Url = url, Version = "1.0", SourceId = "test" },
            DestinationDir = _dir,
            ExpectedSha256 = sha,
            FailoverUrl = failover,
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
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data[prefix..]) }; // 备镜像续传
        });
        var service = Service(handler, new StubVerifier { Result = true });

        var result = await service.DownloadAsync(
            Request(PrimaryUrl, failover: BackupUrl), null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.ReadAllBytes(FinalPath).Should().Equal(data); // 主镜像残留 .part + 备镜像续传 = 全量
    }
}