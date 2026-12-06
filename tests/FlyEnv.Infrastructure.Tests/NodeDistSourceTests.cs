using System.Net;
using System.Text;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Sources;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// Node 官方源：对齐上游 FlyEnv（直接读 nodejs.org/dist/index.json，而非 OneEnv 聚合接口）。
/// 覆盖：产物命名按平台、非 node 模块短路、失败降级为空。
/// </summary>
public sealed class NodeDistSourceTests
{
    private const string IndexJson = """[{"version":"v24.1.0"},{"version":"v22.12.0"}]""";

    private static PackageQuery Query(PlatformId os, string arch = "x64")
        => new() { App = new ModuleFlag("node"), Os = os, Arch = arch, Libc = "-" };

    private static NodeDistSource Source(HttpStatusCode status = HttpStatusCode.OK, string body = IndexJson)
        => new(new HttpClient(new StubHandler(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        })));

    [Fact(DisplayName = "Windows：解析官方索引并生成 win-x64 zip 地址")]
    public async Task Windows_ProducesWinZipUrl()
    {
        var items = await Source().FetchVersionsAsync(Query(PlatformId.Windows), CancellationToken.None);

        items.Should().HaveCount(2);
        items[0].Version.Should().Be("24.1.0");
        items[0].MVersion.Should().Be("24.1");
        items[0].Url.Should().Be("https://nodejs.org/dist/v24.1.0/node-v24.1.0-win-x64.zip");
        items[0].SourceId.Should().Be("builtin.node-dist");
    }

    [Fact(DisplayName = "Linux/macOS：分别生成 tar.xz / tar.gz 地址")]
    public async Task Unix_ProducesTarUrls()
    {
        var linux = await Source().FetchVersionsAsync(Query(PlatformId.Linux, "arm64"), CancellationToken.None);
        var mac = await Source().FetchVersionsAsync(Query(PlatformId.MacOS, "arm64"), CancellationToken.None);

        linux[0].Url.Should().EndWith("node-v24.1.0-linux-arm64.tar.xz");
        mac[0].Url.Should().EndWith("node-v24.1.0-darwin-arm64.tar.gz");
    }

    [Fact(DisplayName = "非 node 模块：不产生网络请求，直接返回空")]
    public async Task OtherModule_ShortCircuits()
    {
        var source = Source(body: "not-json-at-all"); // 若真发请求并解析，这里会炸

        var items = await source.FetchVersionsAsync(
            new PackageQuery { App = new ModuleFlag("nginx"), Os = PlatformId.Windows, Arch = "x64" },
            CancellationToken.None);

        items.Should().BeEmpty();
    }

    [Fact(DisplayName = "索引不可用：降级为空列表，不抛")]
    public async Task NonSuccess_ReturnsEmpty()
    {
        var items = await Source(HttpStatusCode.InternalServerError)
            .FetchVersionsAsync(Query(PlatformId.Windows), CancellationToken.None);

        items.Should().BeEmpty();
    }
}
