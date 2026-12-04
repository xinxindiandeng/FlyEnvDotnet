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
/// 复刻原版接口 POST api.one-env.com/api/version/fetch，超时 30s；
/// 非 2xx / JSON 缺失 / 异常 → 返回空列表（不抛，交由上层 failover，P9 降级）。
/// </summary>
public sealed class OneEnvSource : IPackageSource
{
    private readonly HttpClient _http;
    private const string Endpoint = "https://api.one-env.com/api/version/fetch";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>构造内置源（HttpClient 注入，测试可用桩 handler）。</summary>
    /// <param name="http">注入的 HttpClient。</param>
    public OneEnvSource(HttpClient http) => _http = http;

    /// <inheritdoc />
    public string SourceId => PackageConventions.SourceIdPrefixBuiltin + "one-env";

    /// <inheritdoc />
    public PackageSourceKind Kind => PackageSourceKind.OneEnvApi;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
    {
        // 决策：单源失败不抛，返回空列表 → 上层走自定义源/空降级（验收清单 1）。
        // DEBUG 构建下记录接口调用结果（预编译：Conditional 方法 Release 被剔除，零开销）。
        // arch 按 demo 语义映射：Windows 固定 x86；mac/linux x64→x86、arm64→arm（接口枚举只认 x86/arm，传 x64 会 400）。
        var arch = ApiArch(query.Os, query.Arch);
        TraceDebug($"[pkg][one-env] call POST {Endpoint} app={query.App.Name} os={PlatformTokens.OsToken(query.Os)} arch={arch}");
        try
        {
            var body = new OneEnvQueryBody(query.App.Name, PlatformTokens.OsToken(query.Os), arch);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(body, InfrastructureJsonContext.Default.OneEnvQueryBody);
            using var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(PackageFileConventions.JsonMediaType);

            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = content };
            // 接口按 User-Agent 校验（实测）：.NET HttpClient 默认不发 UA → HTTP 400；
            // 显式设置合理 UA（axios 风格/自定义）→ HTTP 201 返回 {code,msg,data}。
            request.Headers.UserAgent.TryParseAdd("flyenv-desktop/1.0");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(Timeout); // 超时独立控制，避免无限等待。

            using var response = await _http.SendAsync(request, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                TraceDebug($"[pkg][one-env] call FAILED http={(int)response.StatusCode} {response.ReasonPhrase}");
                return Array.Empty<OnlineVersionItem>();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var doc = await JsonSerializer.DeserializeAsync<OneEnvResponse>(stream, InfrastructureJsonContext.Default.OneEnvResponse, ct).ConfigureAwait(false);
            if (doc?.Data is null or { Count: 0 })
            {
                TraceDebug("[pkg][one-env] call OK but response empty (doc.Data null/0)");
                return Array.Empty<OnlineVersionItem>();
            }

            var items = new OnlineVersionItem[doc.Data.Count];
            for (var i = 0; i < doc.Data.Count; i++)
            {
                var d = doc.Data[i];
                items[i] = new OnlineVersionItem { Url = d.Url, Version = d.Version, MVersion = d.MVersion, SourceId = SourceId };
            }

            TraceDebug($"[pkg][one-env] call OK http=200 count={items.Length}");
            return items;
        }
        catch (OperationCanceledException) { throw; } // 取消必须上抛（FLY1006）
        catch (Exception ex)
        {
            // 降级：空列表；DEBUG 记录异常便于定位接口问题。
            TraceDebug($"[pkg][one-env] call EXCEPTION {ex.GetType().Name}: {ex.Message}");
            return Array.Empty<OnlineVersionItem>();
        }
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
