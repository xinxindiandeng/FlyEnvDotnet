using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Infrastructure.Compression;

/// <summary>
/// 按**文件内容**（魔数）分派的安全解压入口：zip 与 tar.gz 走同一套安全与拍平语义。
/// </summary>
/// <remarks>
/// <para><b>为什么不能只看扩展名</b>：GitHub Releases 里有大量"下载地址没有扩展名"的直链
/// （<c>/releases/download/v1/x?os=linux</c>），也有把 tar.gz 命名为 .bin 的。
/// 扩展名不可靠，魔数可靠。</para>
///
/// <para><b>为什么必须有 tar.gz</b>：Linux 生态的发布物绝大多数是 <c>.tar.gz</c>
/// （caddy、frp、etcd…）。只支持 zip 时，这些模块在 Linux 上**全部安装失败**，
/// 报错还是 zip 解析器的 "End of Central Directory record could not be found"——
/// 与"包损坏"完全无法区分。商店全量遍历在 Linux 腿上第一条真实缺陷就是这个。</para>
///
/// <para><b>为什么 xz 只报错不实现</b>：.NET 没有内置 xz 解码器，实现它要带一个原生依赖
/// （liblzma）或几百行托管解码。这里选择**明确报"不支持"**并说清是什么格式，
/// 而不是让它落到"未知格式"或"包损坏"上——把边界说清楚比假装支持更有用。</para>
/// </remarks>
public sealed class SafeArchiveExtractor
{
    // zip 的两种签名：普通条目（PK\x03\x04）与空归档（PK\x05\x06）。
    private static readonly byte[] ZipMagic = [0x50, 0x4B];
    // gzip：1F 8B。
    private static readonly byte[] GzipMagic = [0x1F, 0x8B];
    // xz：FD 37 7A 58 5A 00。
    private static readonly byte[] XzMagic = [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00];

    private readonly SafeZipExtractor _zip = new();

    /// <summary>解压到目标目录（路径受控，zip-slip fail-closed）。</summary>
    /// <param name="archivePath">压缩包路径。</param>
    /// <param name="destDir">目标目录（paths.modules/&lt;app&gt;/&lt;version&gt;/）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="InvalidOperationException">zip-slip 条目，或格式不支持/无法识别。</exception>
    public void Extract(string archivePath, string destDir, CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        var format = DetectFormat(archivePath);

        switch (format)
        {
            case ArchiveFormat.Zip:
                _zip.Extract(archivePath, destDir, ct);
                return;
            case ArchiveFormat.TarGzip:
                ExtractTarGzip(archivePath, destDir, ct);
                return;
            case ArchiveFormat.Xz:
                throw new InvalidOperationException(PackageFileConventions.ArchiveXzUnsupported);
            default:
                throw new InvalidOperationException(string.Format(
                    PackageFileConventions.ArchiveUnknownFormat, DescribeMagic(archivePath)));
        }
    }

    /// <summary>按魔数识别格式（测试可直接调，避免为了测判定而造真实压缩包）。</summary>
    /// <param name="path">文件路径。</param>
    /// <returns>识别出的格式。</returns>
    internal static ArchiveFormat DetectFormat(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> head = stackalloc byte[8];
        var read = fs.Read(head);
        var span = head[..read];

        if (span.Length >= 2 && span[..2].SequenceEqual(ZipMagic))
            return ArchiveFormat.Zip;
        if (span.Length >= 2 && span[..2].SequenceEqual(GzipMagic))
            return ArchiveFormat.TarGzip;
        if (span.Length >= 6 && span[..6].SequenceEqual(XzMagic))
            return ArchiveFormat.Xz;
        return ArchiveFormat.Unknown;
    }

    // 读前 8 字节转成可读描述，用于"未知格式"报错（用户据此能判断自己拿到的是什么）。
    private static string DescribeMagic(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[8];
            var read = fs.Read(head);
            return read == 0 ? "(空文件)" : Convert.ToHexString(head[..read]);
        }
        catch (IOException)
        {
            return "(无法读取)";
        }
    }

    // tar.gz：先过 gzip，再逐条读 tar。
    //
    // 与 zip 的唯一行为差异：拍平在**解压之后**做（见 FlattenSingleWrapper）。
    // 原因是 TarReader 只能顺序前进，要在写第一个文件之前就知道"顶层是否只有一个版本目录"，
    // 得把整个包先读一遍——大包（caddy 40MB、etcd 20MB）解压两遍不值得。
    private void ExtractTarGzip(string archivePath, string destDir, CancellationToken ct)
    {
        var root = Path.GetFullPath(destDir);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using var file = File.OpenRead(archivePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);

        while (reader.GetNextEntry(copyData: false) is { } entry)
        {
            ct.ThrowIfCancellationRequested();

            var relName = entry.Name.TrimStart('/', '\\');
            if (relName.Length == 0)
                continue;

            var full = Path.GetFullPath(Path.Combine(destDir, relName));
            // 与 zip 同一判据：必须落在目标目录内（tar 同样可以被构造出 ../ 条目）。
            if (full != root && !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(string.Format(PackageFileConventions.ZipSlipError, entry.Name));

            if (entry.EntryType is TarEntryType.Directory)
            {
                Directory.CreateDirectory(full);
                continue;
            }

            // 硬链接/符号链接/设备节点一律不解：它们可以把读写引到安装目录之外，
            // 而服务只需要普通文件与目录（tar 里的 symlink 在 Linux 包中确实存在，
            // 典型是 libxxx.so → libxxx.so.1，但我们的模块目录不需要这种约定）。
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                continue;

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
            ApplyTarMode(entry, full);
        }

        FlattenSingleWrapper(destDir);
    }

    // 还原 tar 里记录的权限位。
    // 只保留 rwx 九位：setuid/setgid 不该被一个"装服务的工具"带进用户机器，
    // 这与 zip 路径的 ParseUnixMode（同样只取 0x1FF）保持一致。
    private static void ApplyTarMode(TarEntry entry, string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        var mode = (int)entry.Mode & 0x1FF;
        if (mode == 0)
            return;
        try { File.SetUnixFileMode(path, (UnixFileMode)mode); }
        catch (IOException) { /* 只读挂载等：权限还原失败不该让整个安装失败 */ }
        catch (UnauthorizedAccessException) { }
    }

    // 解压后拍平：恰好一个顶层目录、且目录名是版本包裹形态（caddy_2.10.0_linux_amd64）时，
    // 把它的子项上移一层。与 zip 侧 DetermineWrapper 用的是同一份判定规则。
    private static void FlattenSingleWrapper(string destDir)
    {
        if (!Directory.Exists(destDir))
            return;

        var topEntries = Directory.GetFileSystemEntries(destDir);
        if (topEntries.Length != 1 || !Directory.Exists(topEntries[0]))
            return; // 多个顶层项或顶层是文件 → 不拍平

        var wrapper = Path.GetFileName(topEntries[0]);
        // 复用 zip 的判定：把"单个顶层目录"表达成一条条目名即可（"名字/x" 说明它确实是目录）。
        if (SafeZipExtractor.DetermineWrapper(new[] { wrapper + "/x" }) is null)
            return;

        foreach (var child in Directory.GetFileSystemEntries(topEntries[0]))
        {
            var target = Path.Combine(destDir, Path.GetFileName(child));
            if (Directory.Exists(child))
                Directory.Move(child, target);
            else
                File.Move(child, target, overwrite: true);
        }
        Directory.Delete(topEntries[0], recursive: false);
    }
}

/// <summary>压缩包格式（按魔数识别）。</summary>
public enum ArchiveFormat
{
    /// <summary>无法识别。</summary>
    Unknown,

    /// <summary>zip（PK）。</summary>
    Zip,

    /// <summary>gzip 包裹的 tar（.tar.gz / .tgz）。</summary>
    TarGzip,

    /// <summary>xz 包裹的 tar（.tar.xz）——当前不支持，报错说明。</summary>
    Xz,
}
