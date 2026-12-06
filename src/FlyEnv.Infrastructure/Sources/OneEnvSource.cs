using System.Net.Http;
using System.Text.Json;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Json;

namespace FlyEnv.Infrastructure.Sources;

/// <summary>
/// 内置 OneEnv 聚合源（C2 / I11）。
/// 复刻原版接口 POST api.one-env.com/api/version/fetch；
/// 非 2xx / JSON 缺失 / 异常 → 返回空列表（不抛，交由上层 failover，P9 降级）。
///
/// 备用端点：官方接口是第三方单点，挂了/被墙时整个商店会「全部无版本」。
/// 构造时可给一组兼容端点（同一 POST 契约），按顺序尝试：
/// 连接失败/超时/5xx 才切下一个；2xx 空 data 视为「接口认识该 app 但没有构建」，立即返回，
/// 不做无谓的端点轮询。端点列表来自环境变量 <c>FLYENV_ONENV_ENDPOINTS</c>
/// （分号/逗号分隔，例如自建反代或兼容镜像）。
/// </summary>
public sealed class OneEnvSource : IPackageSource
{
    /// <summary>官方端点（默认，始终排第一）。</summary>
    public const string DefaultEndpoint = "https://api.one-env.com/api/version/fetch";

    /// <summary>备用端点环境变量：分号/逗号分隔的完整 URL 列表。</summary>
    public const string EndpointsEnvVar = "FLYENV_ONENV_ENDPOINTS";

    private readonly HttpClient _http;
    private readonly IReadOnlyList<string> _endpoints;

    // 单端点超时：官方单点慢时不要把整个商店拖成 30s×N，短超时快速失败再切备用。
    private static readonly TimeSpan PerEndpointTimeout = TimeSpan.FromSeconds(12);

    /// <summary>构造内置源（HttpClient 注入，测试可用桩 handler）。</summary>
    /// <param name="http">注入的 HttpClient。</param>
    /// <param name="backupEndpoints">备用端点（可选；为空只用官方端点）。</param>
    public OneEnvSource(HttpClient http, IReadOnlyList<string>? backupEndpoints = null)
    {
        _http = http;
        _endpoints = BuildEndpointList(backupEndpoints);
    }

    /// <summary>按环境变量组装端点（官方 + FLYENV_ONENV_ENDPOINTS 声明的备用端点）。</summary>
    /// <param name="http">注入的 HttpClient。</param>
    /// <returns>已配置备用端点的源。</returns>
    public static OneEnvSource CreateWithFallbacks(HttpClient http)
        => new(http, ParseEndpoints(Environment.GetEnvironmentVariable(EndpointsEnvVar)));

    /// <inheritdoc />
    public string SourceId => PackageConventions.SourceIdPrefixBuiltin + "one-env";

    /// <inheritdoc />
    public PackageSourceKind Kind => PackageSourceKind.OneEnvApi;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
    {
        // 决策：单源失败不抛，返回空列表 → 上层走自定义源/空降级（验收清单 1）。
        // arch 按 demo 语义映射：Windows 固定 x86；mac/linux x64→x86、arm64→arm（接口枚举只认 x86/arm，传 x64 会 400）。
        var arch = ApiArch(query.Os, query.Arch);
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(
                new OneEnvQueryBody(query.App.Name, PlatformTokens.OsToken(query.Os), arch),
                InfrastructureJsonContext.Default.OneEnvQueryBody);

            // 依次尝试端点：传输异常/非 2xx 才切下一个；2xx（含空 data）就定论。
            for (var i = 0; i < _endpoints.Count; i++)
            {
                var (items, retryable) = await TryEndpointAsync(_endpoints[i], bytes, query.App.Name, arch, ct)
                    .ConfigureAwait(false);
                if (items is not null)
                    return items;
                if (!retryable)
                    return Array.Empty<OnlineVersionItem>();
            }

            return Array.Empty<OnlineVersionItem>();
        }
        catch (OperationCanceledException) { throw; } // 取消必须上抛（FLY1006）
        catch (Exception ex)
        {
            // 降级：空列表；DEBUG 记录异常便于定位接口问题。
            TraceDebug($"[pkg][one-env] call EXCEPTION {ex.GetType().Name}: {ex.Message}");
            return Array.Empty<OnlineVersionItem>();
        }
    }

    // 单端点调用：成功（含接口明确回答"没有"）返回非 null；传输失败/5xx 返回 retryable=true。
    private async Task<(IReadOnlyList<OnlineVersionItem>? Items, bool Retryable)> TryEndpointAsync(
        string endpoint, byte[] bodyBytes, string app, string arch, CancellationToken ct)
    {
        TraceDebug($"[pkg][one-env] call POST {endpoint} app={app} arch={arch}");
        try
        {
            using var content = new ByteArrayContent(bodyBytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(PackageFileConventions.JsonMediaType);

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = content };
            // 接口按 User-Agent 校验（实测）：.NET HttpClient 默认不发 UA → HTTP 400；
            // 显式设置合理 UA（axios 风格/自定义）→ HTTP 201 返回 {code,msg,data}。
            request.Headers.UserAgent.TryParseAdd("flyenv-desktop/1.0");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(PerEndpointTimeout); // 超时独立控制，避免无限等待。

            using var response = await _http.SendAsync(request, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                // 任何非 2xx 都切下一个端点：官方对不认识的 app 回 400，而兼容镜像
                // 可能认识更多 app；端点整体故障则是 5xx/超时。代价只是多一次快速请求。
                TraceDebug($"[pkg][one-env] call FAILED http={(int)response.StatusCode} {response.ReasonPhrase}");
                return (null, true);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var doc = await JsonSerializer.DeserializeAsync<OneEnvResponse>(stream, InfrastructureJsonContext.Default.OneEnvResponse, ct).ConfigureAwait(false);
            if (doc?.Data is null or { Count: 0 })
            {
                TraceDebug("[pkg][one-env] call OK but response empty (doc.Data null/0)");
                return (Array.Empty<OnlineVersionItem>(), false);
            }

            var items = new OnlineVersionItem[doc.Data.Count];
            for (var i = 0; i < doc.Data.Count; i++)
            {
                var d = doc.Data[i];
                items[i] = new OnlineVersionItem { Url = d.Url, Version = d.Version, MVersion = d.MVersion, SourceId = SourceId };
            }

            TraceDebug($"[pkg][one-env] call OK http=200 count={items.Length}");
            return (items, false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TraceDebug("[pkg][one-env] endpoint timeout, trying next");
            return (null, true);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // 传输异常（DNS/连接重置/证书）→ 值得切备用端点。
            TraceDebug($"[pkg][one-env] endpoint EXCEPTION {ex.GetType().Name}: {ex.Message}");
            return (null, true);
        }
    }

    private static IReadOnlyList<string> BuildEndpointList(IReadOnlyList<string>? backups)
    {
        var list = new List<string> { DefaultEndpoint };
        if (backups is null)
            return list;

        foreach (var endpoint in backups)
        {
            var trimmed = endpoint.Trim();
            if (trimmed.Length > 0 && !list.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                list.Add(trimmed);
        }

        return list;
    }

    /// <summary>解析备用端点环境变量（分号/逗号/换行分隔；空白与非法项忽略）。</summary>
    /// <param name="raw">环境变量原文（可 null）。</param>
    /// <returns>备用端点列表（不含官方端点）。</returns>
    public static IReadOnlyList<string> ParseEndpoints(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<string>();

        return raw
            .Split([';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            .ToArray();
    }

    // 预编译方式：仅 DEBUG 构建编译（Release 调用点被编译器剔除，零运行时开销）。
    [System.Diagnostics.Conditional("DEBUG")]
    private static void TraceDebug(string message) => Serilog.Log.Debug("{Msg}", message);

    // 接口 arch 枚举映射（对齐 demo：Windows 固定 x86；mac/linux x86_64→x86、arm→arm）。
    private static string ApiArch(PlatformId os, string arch) => os switch
    {
        PlatformId.Windows => "x86",
        _ => arch.Contains("arm", System.StringComparison.OrdinalIgnoreCase) ? "arm" : "x86",
    };
}
