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
}
