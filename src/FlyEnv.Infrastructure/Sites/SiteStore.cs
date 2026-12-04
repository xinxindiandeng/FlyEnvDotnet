using System.Text.Json;
using FlyEnv.Core.Sites;

namespace FlyEnv.Infrastructure.Sites;

/// <summary>
/// 站点存储实现（开发文档 A15 / A6）：单 JSON 文件持久化全部站点。
/// ponytail: 单文件够用（P3 站点量级小）；站点多到单文件锁竞争时升级为分文件 + 目录扫描。
/// </summary>
public sealed class SiteStore : ISiteStore
{
    // 与 RuntimeStore 相同的序列化策略（CamelCase，读写一致）。
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>构造站点存储。</summary>
    /// <param name="filePath">持久化文件路径（如 {data}/sites.json）。</param>
    public SiteStore(string filePath) => _filePath = filePath;

    /// <inheritdoc />
    public async Task SaveAsync(SiteSpec site, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sites = LoadCore().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
            sites[site.Name] = site; // upsert
            await PersistAsync(sites.Values.ToArray(), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string name, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sites = LoadCore().Where(s => !string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            await PersistAsync(sites, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <inheritdoc />
    public SiteSpec? Find(string name)
        => LoadCore().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public IReadOnlyList<SiteSpec> List() => LoadCore();

    // ---- 内部实现 ----

    private SiteSpec[] LoadCore()
    {
        if (!File.Exists(_filePath))
            return Array.Empty<SiteSpec>();
        var json = File.ReadAllText(_filePath);
        return JsonSerializer.Deserialize<SiteSpec[]>(json, JsonOptions) ?? Array.Empty<SiteSpec>();
    }

    private async Task PersistAsync(SiteSpec[] sites, CancellationToken ct)
    {
        // 先写临时文件再原子替换：防止写一半崩溃损坏站点库。
        var tmp = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(sites, JsonOptions);
        await File.WriteAllTextAsync(tmp, json, ct).ConfigureAwait(false);
        File.Move(tmp, _filePath, overwrite: true);
    }
}
