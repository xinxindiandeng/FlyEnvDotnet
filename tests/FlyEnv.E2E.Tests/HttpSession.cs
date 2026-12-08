using System.Globalization;
using System.Net;

namespace FlyEnv.E2ETests;

/// <summary>
/// 带 Cookie 的 HTTP 会话（phpMyAdmin 这类"登录后才有语义"的应用必须用它）。
/// </summary>
/// <remarks>
/// 与 <see cref="E2eEnvironment"/> 的静态探测分开：那边的 GET 是无状态的（看一页就走），
/// 这里的请求要延续同一个 session。刻意 <c>AllowAutoRedirect = false</c>——
/// 登录成功的判据正是"它给了 302 而不是又渲染登录页"，自动跟随会把这条证据吃掉。
/// </remarks>
public sealed class HttpSession : IDisposable
{
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _client;

    /// <summary>构造一个会话。</summary>
    public HttpSession()
    {
        var handler = new SocketsHttpHandler
        {
            CookieContainer = _cookies,
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
        };
        _client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>当前会话里的 Cookie 名列表（不含值：判定"是否已登录"只需要名字）。</summary>
    public IReadOnlyList<string> CookieNames
    {
        get
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Cookie cookie in _cookies.GetAllCookies())
                names.Add(cookie.Name);
            return names.ToList();
        }
    }

    /// <summary>发一个 GET（不跟随重定向）。</summary>
    /// <param name="url">URL。</param>
    /// <param name="host">Host 头。</param>
    /// <returns>探测结果。</returns>
    public Task<HttpProbe> GetAsync(string url, string host)
        => SendAsync(HttpMethod.Get, url, host, null);

    /// <summary>发一个表单 POST（不跟随重定向）。</summary>
    /// <param name="url">URL。</param>
    /// <param name="host">Host 头。</param>
    /// <param name="form">表单字段。</param>
    /// <returns>探测结果。</returns>
    public Task<HttpProbe> PostFormAsync(string url, string host, IReadOnlyDictionary<string, string> form)
        => SendAsync(HttpMethod.Post, url, host, form);

    private async Task<HttpProbe> SendAsync(
        HttpMethod method, string url, string host, IReadOnlyDictionary<string, string>? form)
    {
        using var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(host))
            request.Headers.Host = host;
        if (form is not null)
            request.Content = new FormUrlEncodedContent(form);

        using var response = await _client.SendAsync(request).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
            headers[header.Key] = string.Join(", ", header.Value);
        // 状态码进消息时带 Location，302 的落点本身就是证据。
        if (response.Headers.Location is { } location)
            headers["Location"] = location.ToString();

        return new HttpProbe((int)response.StatusCode, body, headers);
    }

    /// <summary>把探测结果压成一行摘要（断言失败时贴进消息，避免"只说错不说现状"）。</summary>
    /// <param name="probe">探测结果。</param>
    /// <returns>摘要文本。</returns>
    public static string Describe(HttpProbe probe)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"status={probe.Status} location={probe.Header("Location")} body={CliResult.Clip(probe.Body, 600)}");

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}
