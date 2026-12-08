using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Infrastructure.Storage;

/// <summary>
/// 包索引存储（I10 / 验收清单 6）。
/// 复用 AtomicFileStore 做 PackageIndex 原子读写（AOT 安全，禁 SQLite 反射，P12 复用）。
///
/// <para><b>为什么读和写都要按索引路径互斥</b>（两条独立的原因，都实测过）：</para>
/// <list type="number">
/// <item><b>丢更新</b>：索引是"读全量 → 改 → 写全量"，两个并发写各基于同一份旧快照，
/// 后写的把对方刚做的改动抹掉。实测后果：sweep 三并发卸载留下"解压目录已删、索引条目还在"的孤儿条目。
/// 早先靠调用方（<c>ServiceSweepExecutor._indexGate</c>）自己串行——那把不变量放在每个调用方手里，
/// UI / CLI / 对账器都没有，等于没有。</item>
/// <item><b>替换被拒</b>：Windows 上 <c>File.Move(src, dst, overwrite:true)</c> 只要目标文件
/// <b>被任何句柄打开</b>就报 <c>UnauthorizedAccessException</c>——实测三种共享模式
/// （<c>Read</c> / <c>ReadWrite</c> / <c>ReadWrite|Delete</c>）全部被拒，连 <c>FILE_SHARE_DELETE</c> 也不行。
/// 也就是说"读侧放宽共享"治不了根：<b>读句柄不能在替换期间存活</b>。
/// 现场证据就是 sweep 清理时 <c>SaveJsonAsync</c> 报 "Access to the path is denied"。</item>
/// </list>
/// <para>互斥键取<b>索引文件路径</b>而非实例：同一进程里可能有多份 PackageStore（组合根与测试各建一份），
/// 它们读写的是同一个文件，实例级锁挡不住。代价是读也串行——索引只有几 KB、操作在亚毫秒级，
/// 用一把锁换掉"随机丢条目/随机写失败"是划算的。</para>
///
/// <para><b>残留的边界（如实记录）</b>：这里的锁只覆盖同进程。<b>跨进程</b>（GUI 与 CLI 同时装包）
/// 仍可能各写一次、丢一条，或撞上替换被拒（由 <see cref="AtomicFileStore"/> 的退避重试兜住）；
/// 原子替换保证文件永不为半截/损坏，丢的那条由 <see cref="PackageReconciler"/>
/// 在下次启动按磁盘实际情况对账补回/清除。没有加跨进程文件锁，是因为它会把
/// "对账可自愈的偶发问题"换成"锁等待可能挂住安装"。</para>
/// </summary>
public sealed class PackageStore : IPackageStore
{
    // 索引文件路径 → 互斥锁（读+写共用）。键区分大小写不敏感：
    // Windows 上 C:\a 与 c:\a 是同一个文件。
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates =
        new(StringComparer.OrdinalIgnoreCase);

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
        ArgumentNullException.ThrowIfNull(entry);
        var gate = Gate();
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var index = await LoadCoreAsync(ct).ConfigureAwait(false);
            var list = index.Entries.ToList();
            // 落盘存相对路径：整个程序目录搬家（换盘/换中文路径）后仍能找到模块；
            // LoadCoreAsync 会再还原成绝对路径，调用方无需感知。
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
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct)
    {
        var gate = Gate();
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var index = await LoadCoreAsync(ct).ConfigureAwait(false);
            return index.Entries.FirstOrDefault(e => e.Identity.IdentityKey == id.IdentityKey);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
    {
        var gate = Gate();
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var index = await LoadCoreAsync(ct).ConfigureAwait(false);
            if (flag is null) return index.Entries;
            return index.Entries.Where(e => e.Identity.App == flag).ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task RemoveAsync(PackageIdentity id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);
        var gate = Gate();
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var index = await LoadCoreAsync(ct).ConfigureAwait(false);
            var list = index.Entries.Where(e => e.Identity.IdentityKey != id.IdentityKey).ToList();
            await _store.SaveJsonAsync(_indexPath, new PackageIndex { Entries = list }, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    // 本索引文件的互斥锁（读+写共用同一把；进程内共享，见类注释）。
    private SemaphoreSlim Gate()
        => Gates.GetOrAdd(Path.GetFullPath(_indexPath), static _ => new SemaphoreSlim(1, 1));

    // 只允许在持锁时调用：本方法会**打开文件读**，而 Windows 上任何打开的句柄都会
    // 让并发的 File.Move(overwrite) 报拒绝访问（见类注释第 2 条）。
    private async Task<PackageIndex> LoadCoreAsync(CancellationToken ct)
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
