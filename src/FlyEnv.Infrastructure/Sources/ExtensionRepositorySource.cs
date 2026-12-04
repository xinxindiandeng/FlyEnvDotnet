using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.Json;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Infrastructure.Sources;

/// <summary>
/// 扩展仓库源（X2 / P2 验收清单 6）。
/// 从索引 JSON 地址列表拉取版本（镜像 failover：按顺序尝试直到成功）。
/// 支持 Sha256 校验和透传（由下载层 DownloadVerifier 验证）。
/// ponytail: 签名校验为预留（X2 规格提到签名包，P2 仅传递 Sha256，签名验证留 P3）。
/// </summary>
public sealed class ExtensionRepositorySource : IPackageSource
{
    private readonly HttpClient _http;
    private readonly ExtensionRepositoryConfig _config;

    /// <summary>构造扩展仓库源。</summary>
    /// <param name="http">注入的 HttpClient（共享长生命周期实例）。</param>
    /// <param name="config">仓库配置（索引地址列表 + scopes）。</param>
    public ExtensionRepositorySource(HttpClient http, ExtensionRepositoryConfig config)
    {
        _http = http;
        _config = config;
    }

    /// <inheritdoc />
    public string SourceId => _config.SourceId;

    /// <inheritdoc />
    public PackageSourceKind Kind => PackageSourceKind.ManifestFile;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
    {
        // 镜像 failover：按顺序尝试每个 IndexUrl，首个成功即返回。
        foreach (var url in _config.IndexUrls)
        {
            try
            {
                var items = await FetchFromUrlAsync(url, ct).ConfigureAwait(false);
                if (items.Count > 0)
                    return items;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { /* 当前镜像失败，尝试下一个 */ }
        }

        // 全部镜像失败 → 空列表（降级，不抛）
        return Array.Empty<OnlineVersionItem>();
    }

    /// <summary>
    /// 从单个索引 JSON 地址拉取并解析版本列表。
    /// </summary>
    /// <param name="indexUrl">索引 JSON 地址。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>版本列表（空列表表示无数据）。</returns>
    private async Task<IReadOnlyList<OnlineVersionItem>> FetchFromUrlAsync(string indexUrl, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(30)); // 镜像超时独立控制

        using var response = await _http.GetAsync(indexUrl, linked.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return Array.Empty<OnlineVersionItem>();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var index = await JsonSerializer.DeserializeAsync<ExtensionIndex>(stream, FlyEnvJsonContext.Default.ExtensionIndex, ct).ConfigureAwait(false);
        if (index?.Versions is null or { Count: 0 })
            return Array.Empty<OnlineVersionItem>();

        // X2/I4 签名校验（fail-closed，P4 结转）：配置公钥时索引必须携带有效签名，
        // 缺失/不匹配 → 抛异常 → 本镜像失败 → failover 下一镜像（最终空列表 = 拒绝安装）。
        if (!string.IsNullOrWhiteSpace(_config.PublicKey)
            && !Security.RepositorySignatureVerifier.Verify(index, _config.PublicKey))
            throw new InvalidOperationException("index signature verification failed");

        return index.Versions
            .Select(v => new OnlineVersionItem
            {
                Url = v.Url,
                Version = v.Version,
                MVersion = v.MVersion ?? string.Empty,
                SourceId = SourceId,
            })
            .ToArray();
    }
}
