using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 测试替身（集中维护，避免各测试重复定义）。
/// StubHandler：可控 HttpResponse；StubSource：可控源（用于注册表解析）。
/// </summary>

/// <summary>可控 HttpMessageHandler：按请求返回预设响应，或抛异常模拟传输失败。</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

    /// <summary>构造桩处理器。</summary>
    /// <param name="respond">响应工厂。</param>
    public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        => Task.FromResult(_respond(request));
}

/// <summary>可控源：返回预设版本或空，用于源注册表解析与排序断言。</summary>
internal sealed class StubSource : IPackageSource
{
    /// <summary>构造可控源。</summary>
    /// <param name="sourceId">源标识（用于排序/作用域断言）。</param>
    public StubSource(string sourceId) => SourceId = sourceId;

    /// <inheritdoc />
    public string SourceId { get; }

    /// <inheritdoc />
    public PackageSourceKind Kind => PackageSourceKind.ApiTemplate;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
        => new(Array.Empty<OnlineVersionItem>());
}
