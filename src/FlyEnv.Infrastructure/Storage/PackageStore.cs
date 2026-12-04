using System.Text.Json.Serialization;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Infrastructure.Storage;

/// <summary>
/// 包索引存储（I10 / 验收清单 6）。
/// 复用 AtomicFileStore 做 PackageIndex 原子读写（AOT 安全，禁 SQLite 反射，P12 复用）。
/// </summary>
public sealed class PackageStore : IPackageStore
{
    private readonly IAtomicStore _store;
    private readonly string _indexPath;
    private readonly JsonSerializerContext _context;

    /// <summary>构造包索引存储。</summary>
    /// <param name="store">原子文件存储（注入）。</param>
    /// <param name="indexPath">索引文件路径（paths 下）。</param>
    /// <param name="context">JSON 源生成上下文（须含 PackageIndex）。</param>
    public PackageStore(IAtomicStore store, string indexPath, JsonSerializerContext context)
    {
        _store = store;
        _indexPath = indexPath;
        _context = context;
    }

    /// <inheritdoc />
    public async Task RegisterAsync(PackageIndexEntry entry, CancellationToken ct)
    {
        var index = await LoadAsync(ct).ConfigureAwait(false);
        var list = index.Entries.ToList();
        // 落盘存相对路径：整个程序目录搬家（换盘/换中文路径）后仍能找到模块；
        // LoadAsync 会再还原成绝对路径，调用方无需感知。
        var stored = entry with
        {
            ExtractDir = ToStored(entry.ExtractDir),
            ZipPath = ToStored(entry.ZipPath),
        };
        var key = stored.Identity.IdentityKey;
        var idx = list.FindIndex(e => e.Identity.IdentityKey == key);
        if (idx >= 0) list[idx] = stored; else list.Add(stored); // 同键覆盖（upsert）
        await _store.SaveJsonAsync(_indexPath, new PackageIndex { Entries = list }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct)
    {
        var index = await LoadAsync(ct).ConfigureAwait(false);
        return index.Entries.FirstOrDefault(e => e.Identity.IdentityKey == id.IdentityKey);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
    {
        var index = await LoadAsync(ct).ConfigureAwait(false);
        if (flag is null) return index.Entries;
        return index.Entries.Where(e => e.Identity.App == flag).ToArray();
    }

    /// <inheritdoc />
    public async Task RemoveAsync(PackageIdentity id, CancellationToken ct)
    {
        var index = await LoadAsync(ct).ConfigureAwait(false);
        var list = index.Entries.Where(e => e.Identity.IdentityKey != id.IdentityKey).ToList();
        await _store.SaveJsonAsync(_indexPath, new PackageIndex { Entries = list }, ct).ConfigureAwait(false);
    }

    private async Task<PackageIndex> LoadAsync(CancellationToken ct)
    {
        var index = await _store.LoadJsonAsync<PackageIndex>(_indexPath, ct).ConfigureAwait(false)
                    ?? new PackageIndex();
        // 相对路径 → 绝对；老版本索引里的绝对路径如果已失效，按 modules/<app>/<ver> 后缀重新锚定到当前根。
        return index with
        {
            Entries = index.Entries
                .Select(e => e with
                {
                    ExtractDir = ToAbsolute(e.ExtractDir),
                    ZipPath = ToAbsolute(e.ZipPath),
                })
                .ToList(),
        };
    }

    /// <summary>索引文件所在目录 = 程序根（modules/ downloads/ 的父目录）。</summary>
    private string Root => Path.GetDirectoryName(Path.GetFullPath(_indexPath)) ?? AppContext.BaseDirectory;

    /// <summary>绝对 → 根相对（不在根下就原样保留）。</summary>
    private string ToStored(string path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path))
            return path;
        var root = Root;
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return path;
        return Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>根相对 → 绝对；老索引的失效绝对路径按 modules/ 后缀重新锚定。</summary>
    private string ToAbsolute(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;
        var root = Root;
        if (!Path.IsPathRooted(path))
            return Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
        if (Directory.Exists(path))
            return path;
        var marker = Path.DirectorySeparatorChar + "modules" + Path.DirectorySeparatorChar;
        var i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0)
            return path;
        var candidate = Path.Combine(root, "modules", path[(i + marker.Length)..]);
        return Directory.Exists(candidate) ? candidate : path;
    }
}
