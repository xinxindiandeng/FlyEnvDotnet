using System.Net;
using System.Net.Http;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Download;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 备用下载源（GitHub 镜像前缀）测试：默认关闭、只对 GitHub 地址、直连失败才切镜像。
/// 镜像内容是第三方，必须"能直连就绝不走镜像"——这里把顺序语义钉死。
/// </summary>
public sealed class DownloadMirrorTests : IDisposable
{
    private readonly string _dir;
    private readonly List<string> _visited = new();

    public DownloadMirrorTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "dlmirror-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string GitHubUrl = "https://github.com/o/r/releases/download/v1/tool.zip";

    [Fact(DisplayName = "镜像前缀解析：仅接受 https，去重去尾斜杠，忽略非法项")]
    public void Parse_KeepsOnlyHttpsAndDedupes()
    {
        var prefixes = DownloadMirrorConfig.Parse(
            "https://ghfast.top/; http://insecure.example, https://gh-proxy.com/, :bad:, https://ghfast.top");

        prefixes.Should().Equal("https://ghfast.top", "https://gh-proxy.com");
    }

    [Fact(DisplayName = "镜像候选：只改写 GitHub 托管地址，其它主机一律不动")]
    public void Candidates_OnlyForGitHubHosts()
    {
        var mirrors = new[] { "https://ghfast.top" };

        DownloadMirrorConfig.Candidates(GitHubUrl, mirrors).Should().ContainSingle()
            .Which.Should().Be("https://ghfast.top/" + GitHubUrl);
        DownloadMirrorConfig.Candidates("https://nginx.org/download/nginx.zip", mirrors).Should().BeEmpty();
        DownloadMirrorConfig.Candidates(GitHubUrl, Array.Empty<string>()).Should().BeEmpty("未配置镜像时不得改写");
    }

    [Fact(DisplayName = "直连失败 → 切镜像下载成功，落盘内容来自镜像")]
    public async Task DirectFails_MirrorSucceeds()
    {
        var data = new byte[] { 1, 2, 3, 4, 5 };
        var service = new DownloadService(
            new HttpClient(new AsyncStubHandler(req =>
            {
                _visited.Add(req.RequestUri!.AbsoluteUri);
                return Task.FromResult(req.RequestUri.Host == "github.com"
                    ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
            })),
            new StubVerifier(),
            perPackageTimeout: TimeSpan.FromMinutes(1),
            stallTimeout: TimeSpan.FromSeconds(10),
            githubMirrors: ["https://ghfast.top"]);

        var request = new DownloadRequest
        {
            Item = new OnlineVersionItem { Url = GitHubUrl, Version = "1.0", SourceId = "test" },
            DestinationDir = _dir,
            AllowUnverified = true, // 本用例测镜像切换，哈希策略另有用例
        };

        var result = await service.DownloadAsync(request, null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        _visited.Should().HaveCount(2, "先直连、失败后再走镜像各一次");
        _visited[1].Should().StartWith("https://ghfast.top/");
        File.ReadAllBytes(Path.Combine(_dir, DownloadService.DeriveFileName(GitHubUrl))).Should().Equal(data);
    }

    [Fact(DisplayName = "非 GitHub 地址：直连失败也不得交给第三方镜像")]
    public async Task NonGitHubUrl_NeverUsesMirror()
    {
        var resolverCalled = 0;
        var service = new DownloadService(
            new HttpClient(new AsyncStubHandler(req =>
            {
                _visited.Add(req.RequestUri!.AbsoluteUri);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            })),
            new StubVerifier(),
            perPackageTimeout: TimeSpan.FromMinutes(1),
            stallTimeout: TimeSpan.FromSeconds(10),
            githubMirrors: ["https://ghfast.top"],
            redirectResolver: (_, _) =>
            {
                resolverCalled++;
                return Task.FromResult<string?>(null);
            });

        var request = new DownloadRequest
        {
            Item = new OnlineVersionItem { Url = "https://nginx.org/download/nginx-1.28.3.zip", Version = "1.28.3", SourceId = "test" },
            DestinationDir = _dir,
            AllowUnverified = true, // 本用例测镜像切换，哈希策略另有用例
        };

        var result = await service.DownloadAsync(request, null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        _visited.Should().ContainSingle("非 GitHub 包没有镜像候选");
        resolverCalled.Should().Be(1, "直连失败且配置了镜像时允许探测一次重定向，但无重定向则不得走镜像");
    }

    [Fact(DisplayName = "非 GitHub 地址重定向到 GitHub：直连失败后对最终 GitHub 地址走镜像")]
    public async Task NonGitHubRedirectsToGitHub_UsesMirrorAfterDirectFailure()
    {
        const string origin = "https://services.gradle.org/distributions/gradle-8.0.zip";
        const string redirected = "https://github.com/gradle/gradle-distributions/releases/download/v8.0.0/gradle-8.0.zip";
        var data = new byte[] { 9, 8, 7 };
        var service = new DownloadService(
            new HttpClient(new AsyncStubHandler(req =>
            {
                _visited.Add(req.RequestUri!.AbsoluteUri);
                return Task.FromResult(req.RequestUri.Host == "services.gradle.org"
                    ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
            })),
            new StubVerifier(),
            perPackageTimeout: TimeSpan.FromMinutes(1),
            stallTimeout: TimeSpan.FromSeconds(10),
            githubMirrors: ["https://ghfast.top"],
            redirectResolver: (url, _) => Task.FromResult(url == origin ? redirected : null));

        var request = new DownloadRequest
        {
            Item = new OnlineVersionItem { Url = origin, Version = "8.0", SourceId = "test" },
            DestinationDir = _dir,
            AllowUnverified = true, // 本用例测镜像切换，哈希策略另有用例
        };

        var result = await service.DownloadAsync(request, null, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error);
        _visited.Should().Equal(new[] { origin, "https://ghfast.top/" + redirected },
            "先直连原始地址，失败后只镜像重定向到的 GitHub 地址");
        var name = DownloadService.DeriveFileName(origin);
        File.ReadAllBytes(Path.Combine(_dir, name)).Should().Equal(data);
    }

    [Fact(DisplayName = "重定向探测：相对 Location 逐跳解析，到 GitHub 即停（不再访问不可达的后续跳）")]
    public async Task FollowRedirects_ResolvesRelativeHopsAndStopsAtGitHub()
    {
        const string github = "https://github.com/o/r/releases/download/v1/tool.zip";
        var hops = new List<string>();
        using var client = new HttpClient(new AsyncStubHandler(req =>
        {
            hops.Add(req.RequestUri!.AbsoluteUri);
            if (req.RequestUri.Host == "services.gradle.org" && req.RequestUri.AbsolutePath == "/distributions/x.zip")
            {
                var r = new HttpResponseMessage(HttpStatusCode.Redirect);
                r.Headers.Location = new Uri("/redirect/second", UriKind.Relative);
                return Task.FromResult(r);
            }
            if (req.RequestUri.AbsolutePath == "/redirect/second")
            {
                var r = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                r.Headers.Location = new Uri(github);
                return Task.FromResult(r);
            }
            throw new InvalidOperationException("到 GitHub 就应停止，不应访问：" + req.RequestUri);
        }));

        var resolved = await DownloadService.FollowRedirectsToGitHubAsync(
            client, "https://services.gradle.org/distributions/x.zip", CancellationToken.None);

        resolved.Should().Be(github);
        hops.Should().HaveCount(2);
    }

    // 与 DownloadServiceTests 同款桩：校验恒通过，异步 handler 便于并发语义。
    private sealed class AsyncStubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => respond(request);
    }

    private sealed class StubVerifier : IDownloadVerifier
    {
        public bool Result { get; set; } = true;
        public string ComputeSha256(Stream stream) => "stub";
        public Task<bool> VerifySha256Async(string filePath, string? expected, CancellationToken ct)
            => Task.FromResult(Result);
        public bool VerifyManifestSignature(PackageManifest? manifest, string? publicKeyBase64) => Result;
    }
}
