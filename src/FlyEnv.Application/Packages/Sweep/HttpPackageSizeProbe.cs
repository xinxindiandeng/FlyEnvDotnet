using System.Net.Http;
using System.Net.Http.Headers;

namespace FlyEnv.Application.Packages.Sweep;

/// <summary>包体积探测（用于按体积分批；取不到返回 null）。</summary>
public interface IPackageSizeProbe
{
    /// <summary>探测远程包大小。</summary>
    /// <param name="url">下载地址。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>字节数；未知时为 null。</returns>
    Task<long?> ProbeAsync(string url, CancellationToken ct);
}

/// <summary>
/// 基于 HTTP 的包体积探测：先 <c>HEAD</c>，取不到再 <c>GET Range: bytes=0-0</c> 读 <c>Content-Range</c>。
/// </summary>
/// <remarks>
/// <para>为什么需要两步：GitHub Releases 的 <c>HEAD</c> 通常带 <c>Content-Length</c>，
/// 但经过 CDN/对象存储重定向后偶尔会丢（返回 <c>Transfer-Encoding: chunked</c>）。
/// 此时 <c>HEAD</c> 永远拿不到大小——而按体积分批是本轮遍历的核心策略，
/// 拿不到大小就等于所有服务都退化成串行。所以补一条 Range 探测：
/// 只取 1 个字节，<c>Content-Range: bytes 0-0/12345678</c> 里就带着总长。</para>
///
/// <para>失败一律返回 null 而不是抛：体积只是"优化分批"的信息，
/// 探不到不该让整个遍历失败（规划器会把 null 当"小"处理）。</para>
/// </remarks>
public sealed class HttpPackageSizeProbe : IPackageSizeProbe
{
    private readonly HttpClient _http;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>构造探针。</summary>
    /// <param name="http">注入的 HttpClient（与下载共用，复用连接池）。</param>
    public HttpPackageSizeProbe(HttpClient http) => _http = http;

    /// <inheritdoc />
    public async Task<long?> ProbeAsync(string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        var head = await TryHeadAsync(url, ct).ConfigureAwait(false);
        if (head is not null)
            return head;

        return await TryRangeAsync(url, ct).ConfigureAwait(false);
    }

    private async Task<long?> TryHeadAsync(string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(Timeout);
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            var length = response.Content.Headers.ContentLength;
            return length is > 0 ? length : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private async Task<long?> TryRangeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(Timeout);
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            // Content-Range: bytes 0-0/12345678 → 取 "/" 之后的总长。
            var range = response.Content.Headers.ContentRange;
            return range?.Length is > 0 ? range.Length : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }
}
