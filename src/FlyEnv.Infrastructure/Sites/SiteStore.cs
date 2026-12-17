using System.IO;
using System.Text.Json;
using FlyEnv.Core.Sites;

namespace FlyEnv.Infrastructure.Sites;

/// <summary>
/// 站点存储实现（开发文档 A15 / A6）：单 JSON 文件持久化全部站点。
/// ponytail: 单文件够用（P3 站点量级小）；站点多到单文件锁竞争时升级为分文件 + 目录扫描。
/// 并发上限：<c>_gate</c> 只在进程内生效，跨进程（GUI 与 CLI 同时改站点）仍是"最后写入者赢"；
/// 升级路径 = 保存时对 sites.json 加独占锁文件。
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
        // 共享读（允许写/删）：GUI 与 CLI 并存时，一边 List() 一边另一个进程做原子替换，
        // 谁独占句柄都会让另一方失败（Windows 上表现为 sharing violation）。
        using var fs = new FileStream(
            _filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
        return JsonSerializer.Deserialize<SiteSpec[]>(fs, JsonOptions) ?? Array.Empty<SiteSpec>();
    }

    // 替换旧文件的重试预算与退避基数（与 RuntimeStore 同款：目标文件被读句柄占用时 Move 会失败，
    // 按时间给预算，读侧一让开就立刻成功）。
    private static readonly TimeSpan ReplaceBudget = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ReplaceBackoff = TimeSpan.FromMilliseconds(40);

    private async Task PersistAsync(SiteSpec[] sites, CancellationToken ct)
    {
        // 先写临时文件再原子替换：防止写一半崩溃损坏站点库。
        var tmp = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(sites, JsonOptions);
        await File.WriteAllTextAsync(tmp, json, ct).ConfigureAwait(false);
        var started = Environment.TickCount64;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tmp, _filePath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
                                       && Environment.TickCount64 - started < ReplaceBudget.TotalMilliseconds)
            {
                // 另一进程（GUI 与 CLI 并存）正开着站点库：退避后重试，别让一次读把保存打红。
                await Task.Delay(
                    Math.Min(ReplaceBackoff.Milliseconds * attempt, 200), ct).ConfigureAwait(false);
            }
        }
    }
}
