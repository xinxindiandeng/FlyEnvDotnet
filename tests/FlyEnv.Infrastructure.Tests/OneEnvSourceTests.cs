using System.Net;
using System.Text;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Sources;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// OneEnvSource 契约测试：成功解析、非 2xx 降级、传输异常降级（P9 不抛）。
/// 经 StubHandler 注入可控 HTTP 响应，避免真实网络依赖。
/// </summary>
public class OneEnvSourceTests
{
    private static PackageQuery QueryFor(string name) => PackageQuery.From(new ModuleFlag(name), new DefaultPlatformInfo());

    [Fact(DisplayName = "成功响应：解析为版本项并带 builtin 源标识")]
    public async Task Fetch_ValidResponse_ParsesItems()
    {
        const string json = "{\"data\":[{\"url\":\"https://x/php-8.2.zip\",\"version\":\"8.2\",\"mVersion\":\"8.2.0\"}]}";
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        using var http = new HttpClient(handler);
        var source = new OneEnvSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("php"), CancellationToken.None);

        items.Should().ContainSingle();
        items[0].Version.Should().Be("8.2");
        items[0].SourceId.Should().Be("builtin.one-env");
    }

    [Fact(DisplayName = "非 2xx：降级为空列表，不抛")]
    public async Task Fetch_NonSuccess_ReturnsEmpty()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var http = new HttpClient(handler);
        var source = new OneEnvSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("php"), CancellationToken.None);

        items.Should().BeEmpty();
    }

    [Fact(DisplayName = "传输异常：降级为空列表，不抛（P9）")]
    public async Task Fetch_TransportThrows_ReturnsEmpty()
    {
        using var handler = new StubHandler(_ => throw new HttpRequestException("boom"));
        using var http = new HttpClient(handler);
        var source = new OneEnvSource(http);

        var items = await source.FetchVersionsAsync(QueryFor("php"), CancellationToken.None);

        items.Should().BeEmpty();
    }

    // ---- 备用端点（FLYENV_ONENV_ENDPOINTS）：官方单点失败时由备份完成查询 ----

    private const string Backup = "https://backup.example/api/version/fetch";

    [Fact(DisplayName = "官方端点 5xx → 自动切备用端点并返回版本")]
    public async Task Fetch_PrimaryFails_BackupSucceeds()
    {
        const string json = "{\"data\":[{\"url\":\"https://x/node.zip\",\"version\":\"24.1.0\",\"mVersion\":\"24.1\"}]}";
        var visited = new List<string>();
        using var handler = new StubHandler(req =>
        {
            visited.Add(req.RequestUri!.AbsoluteUri);
            return req.RequestUri.AbsoluteUri.Contains("one-env", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
        });
        using var http = new HttpClient(handler);
        var source = new OneEnvSource(http, [Backup]);

        var items = await source.FetchVersionsAsync(QueryFor("node"), CancellationToken.None);

        items.Should().ContainSingle();
        items[0].Version.Should().Be("24.1.0");
        visited.Should().HaveCount(2, "官方失败后必须尝试备用端点");
    }

    [Fact(DisplayName = "官方端点成功时不打扰备用端点")]
    public async Task Fetch_PrimarySucceeds_BackupNotCalled()
    {
        const string json = "{\"data\":[{\"url\":\"https://x/php.zip\",\"version\":\"8.2\",\"mVersion\":\"8.2.0\"}]}";
        var visited = new List<string>();
        using var handler = new StubHandler(req =>
        {
            visited.Add(req.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });
        using var http = new HttpClient(handler);
        var source = new OneEnvSource(http, [Backup]);

        await source.FetchVersionsAsync(QueryFor("php"), CancellationToken.None);

        visited.Should().ContainSingle().Which.Should().Contain("one-env");
    }

    [Fact(DisplayName = "备用端点环境变量解析：分号/逗号分隔，过滤非法 URL")]
    public void ParseEndpoints_FiltersInvalid()
    {
        OneEnvSource.ParseEndpoints("https://a.example/api; ftp://bad, https://b.example/api")
            .Should().Equal("https://a.example/api", "https://b.example/api");
        OneEnvSource.ParseEndpoints(null).Should().BeEmpty();
    }
}
