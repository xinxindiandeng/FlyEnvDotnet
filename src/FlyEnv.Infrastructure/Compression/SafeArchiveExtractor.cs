using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using FlyEnv.Core.PackageContracts;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;

namespace FlyEnv.Infrastructure.Compression;

/// <summary>
/// 按**文件内容**（魔数）分派的安全解压入口：zip / tar.gz / tar.xz / 7z / 单文件可执行包。
/// </summary>
/// <remarks>
/// <para><b>为什么不能只看扩展名</b>：GitHub Releases 里有大量"下载地址没有扩展名"的直链
/// （<c>/releases/download/v1/x?os=linux</c>），也有把 tar.gz 命名为 .bin 的。
/// 扩展名不可靠，魔数可靠。</para>
///
/// <para><b>为什么必须有 tar.xz / 7z</b>：Linux 生态的发布物大量是 <c>.tar.xz</c>
/// （nginx、rabbitmq、zig、swoole-cli…），Windows 上的 Ruby 发布物是 7z。
/// 只支持 zip/tar.gz 时这些模块在商店全量遍历里**全部安装失败**，
/// 而报错只是一句"未知格式"——看不出是缺解码器还是包损坏。</para>
///
/// <para><b>为什么单文件也能算"包"</b>：composer（phar）、mkcert、frankenphp 的发布物
/// 就是一个可执行文件，没有压缩壳。把它们当"未知格式"拒绝，会让这些模块永远装不上；
/// 但也不能无条件把任意字节数组拷进安装目录，所以只接受可执行文件魔数（ELF/PE/Mach-O/shebang/phar）。</para>
///
/// <para><b>安全边界</b>：所有格式共用同一套 zip-slip fail-closed、符号链接/硬链接/设备条目跳过、
/// Unix 可执行位只还原 rwx、条目数与解压总量上限。sharpcompress 只负责解码，
/// 落盘路径全部由这里计算并校验，不调用它的 WriteToDirectory。</para>
/// </remarks>
public sealed class SafeArchiveExtractor
{
    // zip 的两种签名：普通条目（PK\x03\x04）与空归档（PK\x05\x06）。
    private static readonly byte[] ZipMagic = [0x50, 0x4B];
    // gzip：1F 8B。
    private static readonly byte[] GzipMagic = [0x1F, 0x8B];
    // xz：FD 37 7A 58 5A 00。
    private static readonly byte[] XzMagic = [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00];
    // 7z：37 7A BC AF 27 1C。
    private static readonly byte[] SevenZipMagic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    private readonly SafeZipExtractor _zip = new();

    /// <summary>解压到目标目录（路径受控，zip-slip fail-closed）。</summary>
    /// <param name="archivePath">压缩包（或单文件可执行包）路径。</param>
    /// <param name="destDir">目标目录（paths.modules/&lt;app&gt;/&lt;version&gt;/）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="rawFileName">
    /// 单文件包落盘时使用的文件名（通常取下载 URL 的 basename）。
    /// 压缩包路径忽略此参数；null 时退化为下载缓存里的文件名。
    /// </param>
    /// <exception cref="InvalidOperationException">zip-slip 条目、格式不支持/无法识别、或超出解压边界。</exception>
    public void Extract(string archivePath, string destDir, CancellationToken ct, string? rawFileName = null)
    {
        Directory.CreateDirectory(destDir);
        var format = DetectFormat(archivePath);

        switch (format)
        {
            case ArchiveFormat.Zip:
                _zip.Extract(archivePath, destDir, ct);
                return;
            case ArchiveFormat.TarGzip:
                using (var file = File.OpenRead(archivePath))
                using (var gzip = new GZipStream(file, CompressionMode.Decompress))
                    ExtractTar(gzip, destDir, ct);
                FlattenSingleWrapper(destDir);
                return;
            case ArchiveFormat.TarXz:
                using (var file = File.OpenRead(archivePath))
                using (var xz = new XZStream(file))
                    ExtractTar(xz, destDir, ct);
                FlattenSingleWrapper(destDir);
                return;
            case ArchiveFormat.SevenZip:
                ExtractSevenZip(archivePath, destDir, ct);
                FlattenSingleWrapper(destDir);
                return;
            default:
                if (TryExtractRaw(archivePath, destDir, rawFileName, ct))
                    return;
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
            return ArchiveFormat.TarXz;
        if (span.Length >= 6 && span[..6].SequenceEqual(SevenZipMagic))
            return ArchiveFormat.SevenZip;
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

    // tar（gzip/xz 解压后的裸 tar）：逐条读，路径校验与 zip 同级。
    //
    // 与 zip 的唯一行为差异：拍平在**解压之后**做（见 FlattenSingleWrapper）。
    // 原因是 TarReader 只能顺序前进，要在写第一个文件之前就知道"顶层是否只有一个版本目录"，
    // 得把整个包先读一遍——大包（caddy 40MB、etcd 20MB）解压两遍不值得。
    private static void ExtractTar(Stream tarStream, string destDir, CancellationToken ct)
    {
        var root = Path.GetFullPath(destDir);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using var reader = new TarReader(tarStream);
        var entries = 0;
        long totalBytes = 0;

        while (reader.GetNextEntry(copyData: false) is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            CheckEntryCount(++entries);

            var relName = entry.Name.TrimStart('/', '\\');
            if (relName.Length == 0)
                continue;

            var full = ResolveInside(root, prefix, relName, entry.Name);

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

            totalBytes = checked(totalBytes + Math.Max(0, entry.Length));
            CheckTotalBytes(totalBytes);

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
            ApplyTarMode(entry.Mode, full);
        }
    }

    // 7z：元数据（路径/链接/大小/加密）始终由本类校验，落盘优先交给系统解压器。
    //
    // 为什么不能只用 SharpCompress：1.0.0 的 SevenZipReader 对每个条目都新建一条
    // 解压流（从固实块首重解到该条目偏移），RubyInstaller 这种 2 万文件一个块的包
    // 会退化成 O(n²)——实测 5 分钟只解出 26MB，剩余部分以小时计。系统自带的
    // libarchive（Windows 10+ 的 System32\tar.exe、macOS 的 bsdtar）或 7-Zip
    // 顺序扫完只需几秒（同一包实测 4.5 秒）。找不到工具时才退回慢路径。
    private static void ExtractSevenZip(string archivePath, string destDir, CancellationToken ct)
    {
        var root = Path.GetFullPath(destDir);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using var archive = SevenZipArchive.Open(archivePath, new ReaderOptions
        {
            LookForHeader = true,
        });

        // 元数据一次枚举（不解压）：条目数/总量上限在动手之前先卡死。
        var entries = archive.Entries.ToList();
        CheckEntryCount(entries.Count);
        CheckTotalBytes(archive.TotalUncompressSize);

        // 落盘前逐条校验路径并记下"应存在的文件与大小"，系统解压器跑完后据此复核完整性。
        var expected = new List<(string Full, long Size)>(entries.Count);
        foreach (var entry in entries)
        {
            var rawKey = entry.Key;
            if (string.IsNullOrEmpty(rawKey))
                continue;
            var key = rawKey.Replace('\\', '/').TrimStart('/');
            if (key.Length == 0 || entry.IsDirectory)
                continue;

            // 真正加密的条目（非空）拒绝：没有密码就不该解出半截数据。
            // 只按条目判定而不用 SevenZipArchive.IsEncrypted：实测 RubyInstaller 的包
            // 会把 7 个 0 字节的 gem.build_complete 误标为加密，整包拒绝会白白丢掉一个可用安装包。
            if (entry.IsEncrypted && entry.Size > 0)
                throw new InvalidOperationException(PackageFileConventions.ArchiveEncrypted);

            // 链接条目（Unix 7z 可能带 symlink）不在预期清单里；系统解压器会照单落盘，
            // 由 VerifySevenZipExtraction 统一清掉。
            if (!string.IsNullOrEmpty(entry.LinkTarget))
                continue;

            expected.Add((ResolveInside(root, prefix, key, rawKey), entry.Size));
        }

        if (TryRunSystemExtractor(archivePath, root, ct))
        {
            VerifySevenZipExtraction(root, expected, ct);
            return;
        }

        // 慢路径：顺序 reader 只解一遍块（比逐条 OpenEntryStream 好，但对固实块仍是 O(n²)）。
        using var reader = archive.ExtractAllEntries();
        long totalBytes = 0;
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();

            var entry = reader.Entry;
            var rawKey = entry.Key;
            if (string.IsNullOrEmpty(rawKey))
                continue;

            if (entry.IsDirectory)
            {
                var relDir = rawKey.Replace('\\', '/').TrimStart('/');
                if (relDir.Length > 0)
                    Directory.CreateDirectory(ResolveInside(root, prefix, relDir, rawKey));
                continue;
            }

            // 链接条目（Unix 7z 可能带 symlink）不落盘，也不跟随。
            if (!string.IsNullOrEmpty(entry.LinkTarget))
                continue;

            var key = rawKey.Replace('\\', '/').TrimStart('/');
            if (key.Length == 0)
                continue;

            var full = ResolveInside(root, prefix, key, rawKey);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);

            try
            {
                using (var input = reader.OpenEntryStream())
                using (var output = File.Create(full))
                {
                    totalBytes = CopyWithLimit(input, output, totalBytes, ct);
                }
            }
            catch (CryptographicException ex)
            {
                TryDelete(full);
                throw new InvalidOperationException(PackageFileConventions.ArchiveEncrypted, ex);
            }

            ApplySevenZipMode(entry.Attrib, full);
        }
    }

    // 系统解压器：libarchive 前端（tar/bsdtar）或 7-Zip。用 ArgumentList 传参、不经 shell，
    // 路径不参与任何命令行拼接。返回 false 表示机器上没有可用的解压器（退回慢路径）。
    private static bool TryRunSystemExtractor(string archivePath, string destDir, CancellationToken ct)
    {
        var failures = new List<string>();
        foreach (var (exe, kind) in FindSystemExtractors())
        {
            ct.ThrowIfCancellationRequested();

            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (kind == SystemExtractorKind.LibArchive)
            {
                psi.ArgumentList.Add("-x");
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add(archivePath);
                psi.ArgumentList.Add("-C");
                psi.ArgumentList.Add(destDir);
            }
            else
            {
                psi.ArgumentList.Add("x");
                psi.ArgumentList.Add("-y");
                psi.ArgumentList.Add("-bd");
                psi.ArgumentList.Add("-o" + destDir); // 7z 的 -o 必须紧贴目录，不能分开传
                psi.ArgumentList.Add(archivePath);
            }

            try
            {
                using var process = Process.Start(psi);
                if (process is null)
                    continue;

                // 重定向的流要边跑边读：输出量大的包会把子进程卡在写满的管道上。
                var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
                var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
                using var killOnCancel = ct.Register(() => TryKill(process));
                process.WaitForExit();
                ct.ThrowIfCancellationRequested();

                // 0=成功；1=带警告完成（个别属性无法还原）。其余退出码是失败：
                // 换下一个工具再试（libarchive 与 7-Zip 支持的 7z 编码器并不完全重合），
                // 全部失败才报错——不静默退回慢路径，否则错误会变成"解压很久然后内存超限"。
                if (process.ExitCode is 0 or 1)
                    return true;

                var detail = FirstNonEmptyLine(stderr.GetAwaiter().GetResult(), stdout.GetAwaiter().GetResult());
                failures.Add($"{Path.GetFileName(exe)} 退出码 {process.ExitCode}: {detail}");
            }
            catch (Win32Exception)
            {
                // 找到路径却起不来（缺依赖/被杀软隔离等）：换下一个工具。
                continue;
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Format(
                PackageFileConventions.ArchiveExtractFailed, string.Join("；", failures)));
        return false;
    }

    private static IEnumerable<(string Exe, SystemExtractorKind Kind)> FindSystemExtractors()
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows 10 1803+ 自带 libarchive 版 tar.exe（支持 7z），不依赖用户装 7-Zip。
            var systemTar = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (File.Exists(systemTar))
                yield return (systemTar, SystemExtractorKind.LibArchive);
        }

        var sevenZip = FindOnPath(OperatingSystem.IsWindows() ? "7z.exe" : "7z")
            ?? FindOnPath(OperatingSystem.IsWindows() ? "7za.exe" : "7za");
        if (sevenZip is not null)
            yield return (sevenZip, SystemExtractorKind.SevenZip);

        // 只认 bsdtar：GNU tar 不支持 7z，PATH 上叫 tar 的不能盲目调用。
        var bsdtar = FindOnPath("bsdtar");
        if (bsdtar is not null)
            yield return (bsdtar, SystemExtractorKind.LibArchive);
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return null;

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), fileName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // PATH 里的畸形项（含非法字符）跳过。
            }
        }
        return null;
    }

    // 系统解压器跑完后的复核：文件一个不少、大小与头部声明一致、总量不超限，
    // 并清掉链接条目（链接能把后续读写引到安装目录之外）。
    private static void VerifySevenZipExtraction(
        string root, List<(string Full, long Size)> expected, CancellationToken ct)
    {
        foreach (var (full, size) in expected)
        {
            ct.ThrowIfCancellationRequested();
            var file = new FileInfo(full);
            if (!file.Exists || file.Length != size)
                throw new InvalidOperationException(string.Format(
                    PackageFileConventions.ArchiveIncomplete, Path.GetRelativePath(root, full)));
        }

        long totalBytes = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var info in pending.Pop().EnumerateFileSystemInfos())
            {
                // 先判 LinkTarget 再决定是否递归：绝不跟随链接进入安装目录之外。
                if (info.LinkTarget is not null)
                {
                    if (info is DirectoryInfo)
                        Directory.Delete(info.FullName, recursive: false);
                    else
                        File.Delete(info.FullName);
                    continue;
                }
                if (info is DirectoryInfo dir)
                {
                    pending.Push(dir);
                    continue;
                }
                var file = (FileInfo)info;
                totalBytes = checked(totalBytes + file.Length);
                CheckTotalBytes(totalBytes);
                ApplyRwxOnlyMode(file.FullName);
            }
        }
    }

    // 系统解压器会照归档里的权限位落盘（可能带 setuid/setgid/sticky）；
    // 与进程内路径一致，只保留 rwx 九位。
    private static void ApplyRwxOnlyMode(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            var mode = File.GetUnixFileMode(path);
            var masked = (UnixFileMode)((int)mode & 0x1FF);
            if (masked != mode && masked != 0)
                File.SetUnixFileMode(path, masked);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { /* 已退出 */ }
        catch (NotSupportedException) { }
    }

    private static string FirstNonEmptyLine(string stderr, string stdout)
    {
        foreach (var text in new[] { stderr, stdout })
        {
            foreach (var line in text
                         .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Reverse())
            {
                if (line.Length > 0)
                    return line.Length > 300 ? line[..300] : line;
            }
        }
        return "(无输出)";
    }

    private enum SystemExtractorKind
    {
        SevenZip,
        LibArchive,
    }

    // 单文件可执行包：只接受明确的"这是可执行文件"魔数，防止把 HTML 错误页/损坏包当成程序拷进去。
    private static bool TryExtractRaw(string archivePath, string destDir, string? rawFileName, CancellationToken ct)
    {
        using (var fs = File.OpenRead(archivePath))
        {
            Span<byte> head = stackalloc byte[8];
            var read = fs.Read(head);
            head = head[..read];
            var looksExecutable = IsExecutableHeader(head)
                || (rawFileName?.EndsWith(".phar", StringComparison.OrdinalIgnoreCase) ?? false)
                || (rawFileName?.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ?? false)
                || (rawFileName?.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ?? false);
            if (!looksExecutable)
                return false;
        }

        ct.ThrowIfCancellationRequested();

        var name = SanitizeFileName(rawFileName ?? Path.GetFileName(archivePath));
        var dest = Path.Combine(destDir, name);
        File.Copy(archivePath, dest, overwrite: true);

        // 单文件包没有压缩头记录权限位，但下载缓存是 0644；不补执行位在 Unix 上必然 Permission denied。
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(dest, (UnixFileMode)0b111_101_101); } // 0755
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return true;
    }

    // ELF / PE / Mach-O / shebang / PHP phar（<?php）。HTML 错误页（'<' 开头但不是 <?php）不匹配。
    private static bool IsExecutableHeader(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 4 && head[0] == 0x7F && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F')
            return true; // ELF
        if (head.Length >= 2 && head[0] == (byte)'M' && head[1] == (byte)'Z')
            return true; // PE / DOS
        if (head.Length >= 2 && head[0] == (byte)'#' && head[1] == (byte)'!')
            return true; // #! 脚本
        if (head.Length >= 4 && head[..4].SequenceEqual("<?php"u8))
            return true; // PHP phar（部分版本没有 shebang）

        // Mach-O（32/64 位、大小端）与 universal binary。
        ReadOnlySpan<byte> machOMagic = [0xFE, 0xED, 0xFA, 0xCE, 0xFE, 0xED, 0xFA, 0xCF,
                                          0xCE, 0xFA, 0xED, 0xFE, 0xCF, 0xFA, 0xED, 0xFE,
                                          0xCA, 0xFE, 0xBA, 0xBE];
        if (head.Length >= 4)
        {
            for (var i = 0; i + 4 <= machOMagic.Length; i += 4)
            {
                if (head[..4].SequenceEqual(machOMagic.Slice(i, 4)))
                    return true;
            }
        }
        return false;
    }

    // 路径校验：必须落在目标目录内；唯一的例外是"恰好等于目标目录自身"（拍平层目录条目）。
    private static string ResolveInside(string root, string prefix, string relName, string displayName)
    {
        var full = Path.GetFullPath(Path.Combine(root, relName));
        if (full != root && !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(string.Format(PackageFileConventions.ZipSlipError, displayName));
        return full;
    }

    // 还原 tar 里记录的权限位。只保留 rwx 九位：setuid/setgid 不该被一个"装服务的工具"带进用户机器。
    private static void ApplyTarMode(UnixFileMode mode, string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        var bits = (int)mode & 0x1FF;
        if (bits == 0)
            return;
        try { File.SetUnixFileMode(path, (UnixFileMode)bits); }
        catch (IOException) { /* 只读挂载等：权限还原失败不该让整个安装失败 */ }
        catch (UnauthorizedAccessException) { }
    }

    // 7z 的 Unix 权限位在高 16 位（与 zip 的 ExternalAttributes 同一布局）；Windows 下忽略。
    private static void ApplySevenZipMode(int? attrib, string path)
    {
        if (OperatingSystem.IsWindows() || attrib is null)
            return;
        var bits = (attrib.Value >> 16) & 0x1FF;
        if (bits == 0)
            return;
        try { File.SetUnixFileMode(path, (UnixFileMode)bits); }
        catch (IOException) { }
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

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static long CopyWithLimit(Stream input, Stream output, long totalSoFar, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                totalSoFar = checked(totalSoFar + read);
                CheckTotalBytes(totalSoFar);
                output.Write(buffer, 0, read);
            }
            return totalSoFar;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void CheckEntryCount(int count)
    {
        if (count > PackageFileConventions.MaxArchiveEntries)
            throw new InvalidOperationException(string.Format(
                PackageFileConventions.ArchiveTooManyEntries, PackageFileConventions.MaxArchiveEntries));
    }

    private static void CheckTotalBytes(long bytes)
    {
        if (bytes > PackageFileConventions.MaxArchiveBytes)
            throw new InvalidOperationException(string.Format(
                PackageFileConventions.ArchiveTooLarge, PackageFileConventions.MaxArchiveBytes));
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = new char[name.Length];
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            chars[i] = c is '/' or '\\' || Array.IndexOf(invalid, c) >= 0 ? '_' : c;
        }
        var cleaned = new string(chars).Trim();
        return cleaned.Length == 0 || cleaned is "." or ".." ? "package" : cleaned;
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

    /// <summary>xz 包裹的 tar（.tar.xz）。</summary>
    TarXz,

    /// <summary>7z。</summary>
    SevenZip,
}
