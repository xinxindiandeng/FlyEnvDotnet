using System.Collections.Generic;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace FlyEnv.Infrastructure.Compression;

/// <summary>
/// 安全解压（I11 / 验收清单 5）。
/// 逐条目校验路径落在目标目录内，拦截 zip-slip（../ 或绝对路径）恶意条目。
/// 若压缩包只有一个顶层目录且无顶层文件，则剥离该目录（拍平），使目标目录即内容根
/// （与全部 binLayout 的 {root}/... 约定一致；nginx 等官方 zip 自带 nginx-&lt;ver&gt;/ 包裹层）。
/// 例外：唯一顶层目录为内容结构目录（bin/、pgsql/ 等）时不拍平——这类包本身以内容根平铺，
/// 拍平会误删真实层级（如 bin/redis-server 被拍成 redis-server、pgsql/bin/pg_ctl 的 pgsql 被剥掉，
/// 破坏对应 binLayout 命中）。
/// </summary>
public sealed class SafeZipExtractor
{
    // 版本形态（nginx-1.31.4 / 8.0.40-winx64 / v2.1…）判据：仅此形态的顶层目录视为版本包裹层。
    private static readonly Regex VersionLikeTopDir =
        new(@"(?:^|[-_.])(v?\d+\.\d+(?:\.\d+)*)(?:[-_.].*)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// 解压到目标目录（路径受控）。
    /// </summary>
    /// <param name="zipPath">压缩包路径。</param>
    /// <param name="destDir">目标目录（paths.modules/&lt;app&gt;/&lt;version&gt;/）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="InvalidOperationException">命中 zip-slip 条目时抛出（fail-closed）。</exception>
    public void Extract(string zipPath, string destDir, CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        // 决策：以目标目录绝对路径为前缀，所有条目必须落入其下（验收清单 5）。
        var root = Path.GetFullPath(destDir);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > PackageFileConventions.MaxArchiveEntries)
            throw new InvalidOperationException(string.Format(
                PackageFileConventions.ArchiveTooManyEntries, PackageFileConventions.MaxArchiveEntries));

        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            totalBytes = checked(totalBytes + Math.Max(0, entry.Length));
            if (totalBytes > PackageFileConventions.MaxArchiveBytes)
                throw new InvalidOperationException(string.Format(
                    PackageFileConventions.ArchiveTooLarge, PackageFileConventions.MaxArchiveBytes));
        }

        // 拍平层前缀（形如 "nginx-1.31.4/"）或 null（顶层为内容目录/多顶层/顶层文件时不拍平）。
        var wrapperRel = DetermineWrapper(archive.Entries.Select(static e => e.FullName));

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var relName = StripWrapper(entry.FullName, wrapperRel);
            var full = Path.GetFullPath(Path.Combine(destDir, relName));
            // 判据：条目必须落在目标目录之内。唯一放行的边界情形是「恰好等于目标目录自身」——
            // 拍平层自己那条目录条目（"nginx-1.28.3/"）剥离前缀后相对名为空字符串，
            // 归一化结果就是 destDir（不带尾分隔符），若强行要求 StartsWith(带尾分隔符的前缀)
            // 必然不成立，会被自家判据当成逃逸拦死。实测官方 nginx 1.28.3 win64 包就带这条条目
            // （报错「zip-slip 拦截：nginx-1.28.3/」），因此这条放行不是理论洁癖。
            if (full != root && !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(string.Format(PackageFileConventions.ZipSlipError, entry.FullName));

            // 目录条目：以分隔符结尾，或剥离后相对名为空（= 拍平层自身，指的就是 destDir）。
            if (relName.Length == 0 || relName.EndsWith('/') || relName.EndsWith('\\'))
            {
                Directory.CreateDirectory(full); // 对 root 幂等（方法开头已创建）
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
            ApplyUnixMode(entry, full);
        }
    }

    /// <summary>
    /// 解析 zip 条目「外部属性」里的 Unix 权限位（高 16 位；低 9 位为 rwx）。
    /// 返回 null 表示压缩包没有记录 Unix 权限（典型：在 Windows 上打的包），
    /// 此时不应臆测权限，保持解压默认值。
    /// </summary>
    /// <param name="externalAttributes">ZipArchiveEntry.ExternalAttributes。</param>
    /// <returns>权限位（仅 rwx 九位）；未记录返回 null。</returns>
    internal static UnixFileMode? ParseUnixMode(int externalAttributes)
    {
        // 高 16 位 = Unix mode（含文件类型位），低 16 位是 DOS 属性。
        var mode = (externalAttributes >> 16) & 0xFFF; // 0o7777（含 setuid/setgid/sticky）
        if (mode == 0)
            return null;
        return (UnixFileMode)(mode & 0x1FF); // 只保留 rwx 九位
    }

    // 还原 Unix 可执行位。
    //
    // 为什么必须做：Unix 上「文件存在」不等于「能执行」。zip 里记录的可执行位若不还原，
    // 解压出来的 apphost/脚本就是 0644，Process.Start 直接抛 Permission denied——
    // 表现为「服务启动失败」，而错误信息只提到进程路径，很难联想到解压环节。
    // 只在记录了权限时还原（ParseUnixMode 返回 null 就跳过），不猜、不越权。
    private static void ApplyUnixMode(ZipArchiveEntry entry, string path)
    {
        if (OperatingSystem.IsWindows())
            return; // Windows 无 Unix 权限位；调用会抛 PlatformNotSupportedException
        var mode = ParseUnixMode(entry.ExternalAttributes);
        if (mode is null)
            return;
        try { File.SetUnixFileMode(path, mode.Value); }
        catch (IOException) { /* 只读挂载等：权限还原失败不该让整个安装失败 */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 判定是否需要拍平：仅当压缩包恰好一个顶层目录、无顶层文件、且该目录名为版本包裹形态
    /// （nginx-1.31.4 等）时返回该目录前缀；bin/、pgsql/ 等内容结构目录与其余情形返回 null。
    /// </summary>
    /// <remarks>
    /// 入参是**条目名序列**而不是 zip 条目：tar.gz 走同一套判定，
    /// 两处各写一份的话，拍平规则迟早会分叉（一个拍平一个不拍平，同一个模块在
    /// Windows 和 Linux 上布局不同——这正是最难查的那类问题）。
    /// </remarks>
    internal static string? DetermineWrapper(IEnumerable<string> entryNames)
    {
        string? top = null;
        foreach (var entryName in entryNames)
        {
            var name = entryName.TrimStart('/', '\\');
            if (name.Length == 0) continue;
            var sep = name.IndexOfAny(new[] { '/', '\\' });
            if (sep < 0) return null; // 顶层有文件 → 不拍平
            var seg = name[..(sep + 1)];
            if (top is null) top = seg;
            else if (!string.Equals(top, seg, StringComparison.OrdinalIgnoreCase))
                return null; // 多个顶层目录 → 不拍平
        }
        if (top is null) return null; // 无条目

        // 顶层目录名含语义版本（nginx-1.31.4）→ 版本包裹层，拍平；否则视为内容根结构，保留。
        return VersionLikeTopDir.IsMatch(top.TrimEnd('/', '\\')) ? top : null;
    }

    // 条目路径去掉拍平层前缀；wrapperRel 为 null 时原样返回。
    internal static string StripWrapper(string fullName, string? wrapperRel)
    {
        if (wrapperRel is null) return fullName;
        return fullName.StartsWith(wrapperRel, StringComparison.OrdinalIgnoreCase)
            ? fullName[wrapperRel.Length..]
            : fullName;
    }
}
