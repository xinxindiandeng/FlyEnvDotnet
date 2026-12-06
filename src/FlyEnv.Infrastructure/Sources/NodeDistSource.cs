using System.Net.Http;
using System.Text.Json;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Json;

namespace FlyEnv.Infrastructure.Sources;

/// <summary>
/// 内置 Node.js 官方源（对齐上游 FlyEnv 的 Node 模块：不查 OneEnv 聚合接口，
/// 直接读 <c>https://nodejs.org/dist/index.json</c> 官方发布索引）。
///
/// 存在的理由：OneEnv 接口对 <c>app=node</c> 返回 HTTP 400（实测），
/// 于是 Node 在商店里永远是 NoVersion——而上游是能从 nodejs.org 装 Node 的。
/// 聚合接口终究是第三方单点，这里补一个**厂商直连**的备用路径：
/// 即使 OneEnv 整站不可用，Node 仍可列出并下载。
///
/// 产物命名是 Node 官方稳定约定：
/// win → node-v{ver}-win-{arch}.zip；linux → -linux-{arch}.tar.xz；macos → -darwin-{arch}.tar.gz。
/// 只取最近 <see cref="MaxVersions"/> 个稳定版（索引全文有上千条，UI 没有翻历史的用途）。
/// 失败一律降级为空列表（不抛，交由上层 failover，与其它源同策略）。
/// </summary>
public sealed class NodeDistSource : IPackageSource
{
    private const string IndexUrl = "https://nodejs.org/dist/index.json";
    private const int MaxVersions = 30;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;

    /// <summary>构造 Node 官方源。</summary>
    /// <param name="http">注入的 HttpClient（与其它源共享同一实例）。</param>
    public NodeDistSource(HttpClient http) => _http = http;

    /// <inheritdoc />
    public string SourceId => PackageConventions.SourceIdPrefixBuiltin + "node-dist";

    /// <inheritdoc />
    public PackageSourceKind Kind => PackageSourceKind.VendorApi;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
    {
        // 范围隔离：注册表里属于「内置源」桶（对所有模块都会被调用），必须短路。
        if (!string.Equals(query.App.Name, "node", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<OnlineVersionItem>();

        // 平台/架构从查询投影（剥离 OperatingSystem.IsXxx 分支）。
        if (!TryPlatformToken(query, out var osToken, out var archToken, out var extension))
            return Array.Empty<OnlineVersionItem>();

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(Timeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, IndexUrl);
            request.Headers.UserAgent.TryParseAdd("flyenv-desktop/1.0");
            using var response = await _http.SendAsync(request, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return Array.Empty<OnlineVersionItem>();

            await using var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            var releases = await JsonSerializer
                .DeserializeAsync(stream, InfrastructureJsonContext.Default.NodeDistReleaseArray, linked.Token)
                .ConfigureAwait(false);
            return releases is null or { Length: 0 }
                ? Array.Empty<OnlineVersionItem>()
                : BuildItems(releases, osToken, archToken, extension);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Array.Empty<OnlineVersionItem>(); // 超时按降级处理（真实取消仍上抛）
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Array.Empty<OnlineVersionItem>(); }
    }

    // 索引按发布时间倒序，前 N 条即最新稳定版；version 带 v 前缀，去掉后与版本探针一致。
    private static IReadOnlyList<OnlineVersionItem> BuildItems(
        NodeDistRelease[] releases, string osToken, string archToken, string extension)
    {
        var items = new List<OnlineVersionItem>(Math.Min(releases.Length, MaxVersions));
        foreach (var release in releases)
        {
            if (items.Count >= MaxVersions)
                break;

            var version = release.Version.TrimStart('v', 'V');
            if (!Version.TryParse(version, out var parsed))
                continue;

            items.Add(new OnlineVersionItem
            {
                Version = version,
                MVersion = $"{parsed.Major}.{parsed.Minor}",
                Url = string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "https://nodejs.org/dist/v{0}/node-v{0}-{1}-{2}.{3}",
                    version, osToken, archToken, extension),
                SourceId = PackageConventions.SourceIdPrefixBuiltin + "node-dist",
            });
        }

        return items;
    }

    // 平台/架构 → 官方产物命名（不支持的组合返回 false，不猜）。
    private static bool TryPlatformToken(PackageQuery query, out string osToken, out string archToken, out string extension)
    {
        archToken = query.Arch.ToLowerInvariant() switch
        {
            "x64" or "amd64" => "x64",
            "arm64" or "aarch64" => "arm64",
            "x86" or "i386" or "i686" => "x86",
            _ => string.Empty,
        };

        (osToken, extension) = query.Os switch
        {
            PlatformId.Windows => ("win", "zip"),
            PlatformId.Linux => ("linux", "tar.xz"),
            PlatformId.MacOS => ("darwin", "tar.gz"),
            _ => (string.Empty, string.Empty),
        };

        // Windows 只有 x64/arm64/x86，Linux 没有 x86 官方包——按官方实际产物收敛。
        if (osToken.Length == 0 || archToken.Length == 0)
            return false;
        return query.Os != PlatformId.Linux || archToken != "x86";
    }
}
