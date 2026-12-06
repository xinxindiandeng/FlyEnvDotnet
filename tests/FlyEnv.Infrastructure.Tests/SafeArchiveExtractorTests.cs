using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using FlyEnv.Infrastructure.Compression;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// SafeArchiveExtractor 契约测试：按魔数分派、tar.gz 安全语义与 zip 对齐、拍平规则一致。
/// </summary>
/// <remarks>
/// 为什么值得单独测：Linux 生态的发布物大多是 <c>.tar.gz</c>，而 zip-slip 这类攻击在
/// tar 里同样可行（<c>../</c> 条目）。如果只测 zip，等于把 tar 这条新增路径当"不会出错"。
/// </remarks>
public class SafeArchiveExtractorTests
{
    private static readonly SafeArchiveExtractor Extractor = new();

    private static string TempFile(string suffix)
        => Path.Combine(Path.GetTempPath(), "flyenv-arc-" + Guid.NewGuid().ToString("N") + suffix);

    private static string TempDir()
        => Path.Combine(Path.GetTempPath(), "flyenv-arcout-" + Guid.NewGuid().ToString("N"));

    // 造 tar.gz：条目 = (名字, 内容, 权限)；mode 为 null 时用默认 0644。
    private static void WriteTarGz(string path, params (string Name, string? Content, UnixFileMode? Mode)[] entries)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var writer = new TarWriter(gzip, TarEntryFormat.Pax);
        foreach (var (name, content, mode) in entries)
        {
            var entry = content is null
                ? new PaxTarEntry(TarEntryType.Directory, name)
                : new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)),
                };
            if (mode is not null)
                entry.Mode = mode.Value;
            writer.WriteEntry(entry);
        }
    }

    [Fact(DisplayName = "魔数识别：zip / tar.gz / tar.xz / 7z / 未知 各自归类")]
    public void DetectFormat_ByMagic()
    {
        var zip = TempFile(".zip");
        var gz = TempFile(".bin");
        var xz = TempFile(".xz");
        var sevenZip = TempFile(".dat");
        var other = TempFile(".dat");
        try
        {
            using (var a = ZipFile.Open(zip, ZipArchiveMode.Create))
                a.CreateEntry("x.txt").Open().Write("x"u8);

            WriteTarGz(gz, ("a.txt", "a", null));
            File.WriteAllBytes(xz, [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00, 0x01, 0x02]);
            File.WriteAllBytes(sevenZip, [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04]);
            File.WriteAllBytes(other, "not-an-archive"u8.ToArray());

            SafeArchiveExtractor.DetectFormat(zip).Should().Be(ArchiveFormat.Zip);
            // 扩展名是 .bin 也照样按内容识别——发布地址常常没有扩展名。
            SafeArchiveExtractor.DetectFormat(gz).Should().Be(ArchiveFormat.TarGzip);
            SafeArchiveExtractor.DetectFormat(xz).Should().Be(ArchiveFormat.TarXz);
            SafeArchiveExtractor.DetectFormat(sevenZip).Should().Be(ArchiveFormat.SevenZip);
            SafeArchiveExtractor.DetectFormat(other).Should().Be(ArchiveFormat.Unknown);
        }
        finally
        {
            foreach (var p in new[] { zip, gz, xz, sevenZip, other })
                File.Delete(p);
        }
    }

    [Fact(DisplayName = "tar.gz：单一版本包裹目录被拍平（caddy_2.10.0_linux_amd64/caddy → {root}/caddy）")]
    public void TarGz_SingleVersionWrapper_Flattens()
    {
        var gz = TempFile(".tar.gz");
        var dest = TempDir();
        try
        {
            WriteTarGz(gz,
                ("caddy_2.10.0_linux_amd64/", null, null),
                ("caddy_2.10.0_linux_amd64/caddy", "bin", null),
                ("caddy_2.10.0_linux_amd64/LICENSE", "lic", null));

            Extractor.Extract(gz, dest, CancellationToken.None);

            File.ReadAllText(Path.Combine(dest, "caddy")).Should().Be("bin");
            File.ReadAllText(Path.Combine(dest, "LICENSE")).Should().Be("lic");
            Directory.Exists(Path.Combine(dest, "caddy_2.10.0_linux_amd64")).Should().BeFalse();
        }
        finally
        {
            File.Delete(gz);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "tar.gz：顶层是内容目录（bin/）时不拍平——与 zip 侧同一判据")]
    public void TarGz_ContentRoot_NotFlattened()
    {
        var gz = TempFile(".tar.gz");
        var dest = TempDir();
        try
        {
            WriteTarGz(gz,
                ("bin/", null, null),
                ("bin/redis-server", "bin", null));

            Extractor.Extract(gz, dest, CancellationToken.None);

            // bin/ 不是版本包裹层，拍平会把 bin/redis-server 变成 redis-server，破坏 binLayout。
            File.Exists(Path.Combine(dest, "bin", "redis-server")).Should().BeTrue();
        }
        finally
        {
            File.Delete(gz);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "tar.gz：多顶层项时不拍平")]
    public void TarGz_MultipleTops_NotFlattened()
    {
        var gz = TempFile(".tar.gz");
        var dest = TempDir();
        try
        {
            WriteTarGz(gz, ("a-1.0.0/x", "1", null), ("b-1.0.0/y", "2", null));

            Extractor.Extract(gz, dest, CancellationToken.None);

            File.Exists(Path.Combine(dest, "a-1.0.0", "x")).Should().BeTrue();
            File.Exists(Path.Combine(dest, "b-1.0.0", "y")).Should().BeTrue();
        }
        finally
        {
            File.Delete(gz);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "tar.gz：../ 逃逸条目必须 fail-closed（与 zip-slip 同级）")]
    public void TarGz_PathTraversal_Throws()
    {
        var gz = TempFile(".tar.gz");
        var dest = TempDir();
        // 逃逸目标在 dest 的父目录里。**必须在开始时也删一次**：上一次注入式反证
        // （临时把守卫改成 if(false)）会真的把它写出来，残留会让这条用例"假红"——
        // 第一次遇到时排查了半天，以为守卫没生效。
        var escaped = Path.Combine(Path.GetDirectoryName(dest)!, "evil.txt");
        try
        {
            if (File.Exists(escaped)) File.Delete(escaped);
            WriteTarGz(gz, ("../evil.txt", "pwn", null));

            var act = () => Extractor.Extract(gz, dest, CancellationToken.None);

            act.Should().Throw<InvalidOperationException>().WithMessage("*zip-slip*");
            File.Exists(escaped).Should().BeFalse();
        }
        finally
        {
            File.Delete(gz);
            if (File.Exists(escaped)) File.Delete(escaped);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "tar.gz：符号链接条目被跳过（不把读写引到安装目录之外）")]
    public void TarGz_SymbolicLink_Skipped()
    {
        var gz = TempFile(".tar.gz");
        var dest = TempDir();
        try
        {
            using (var file = File.Create(gz))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            using (var writer = new TarWriter(gzip, TarEntryFormat.Pax))
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "link")
                {
                    LinkName = "/etc/passwd",
                });
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "real.txt")
                {
                    DataStream = new MemoryStream("ok"u8.ToArray()),
                });
            }

            Extractor.Extract(gz, dest, CancellationToken.None);

            File.Exists(Path.Combine(dest, "link")).Should().BeFalse();
            File.ReadAllText(Path.Combine(dest, "real.txt")).Should().Be("ok");
        }
        finally
        {
            File.Delete(gz);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "tar.xz：能真正解出内容并按同规则拍平单一包裹目录")]
    public void TarXz_ExtractsAndFlattens()
    {
        // 220 字节的真实 tar.xz（wrap-1.2.3/a.txt）；用真包而不是伪造魔数，
        // 否则 XZStream 与 TarReader 的衔接错误会漏掉。
        const string fixture =
            "/Td6WFoAAATm1rRGBMCcAYBQIQEWAAAAAAAAAPfhHbvgJ/8AlF0AO5yIRrl6WmTyRqcvLBP1Ag/Jk7K2tMkw2csz28kg/uIW0se9NFwbT7lwMX9aJZKqK7igpyUzDmcFtVNEIq+fOlSLyUs/70gnUchVLYaaCKmkzNlG3VQfiYa8FehlkFlWPjk2LhGoWchRM8NLy0MMGPwj8OeRw/1WV/+bUo2XW5Vng6B3MshZWH5XR1F+hqZiTXGcAACPk4uC9e5reQABuAGAUAAA/vRJibHEZ/sCAAAAAARZWg==";
        var xz = TempFile(".tar.xz");
        var dest = TempDir();
        try
        {
            File.WriteAllBytes(xz, Convert.FromBase64String(fixture));

            Extractor.Extract(xz, dest, CancellationToken.None);

            File.ReadAllText(Path.Combine(dest, "a.txt")).Should().Be("hello");
            Directory.Exists(Path.Combine(dest, "wrap-1.2.3")).Should().BeFalse();
        }
        finally
        {
            File.Delete(xz);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "7z：能真正解出内容并按同规则拍平单一版本包裹目录")]
    public void SevenZip_ExtractsAndFlattens()
    {
        // 236 字节的真实 7z（tool-1.0.0/a.txt + tool-1.0.0/nested/b.txt，libarchive 生成）。
        // 用真包而不是伪造魔数：7z 的头部/编码器组合很多，伪造字节走不到解码路径。
        const string fixture =
            "N3q8ryccAAMYBo6mqgAAAAAAAAAiAAAAAAAAADk84FIANBlJ7o4ci+UuNGf0mCu4n//9A7AAAACBMweuD89dLwwHyEOAg4Fb/6x2z3g/Dmy7/bUF3+ufHxh9P4htkv2dSgNCspM6TKUkMV5X3gvfqDJckgW4rTAnEN8Va/Au7J07cTaQXL6DUFo5JHhVUDH3Oxjm7GpBeCpllIsHTdyTpmEL0R5VtsP5EjCxu2vP7U7Vm5qiU1bFYS0AGbM0tE9uWP63Z///jeKAABcGFgEJgJQABwsBAAEjAwEBBV0AAIAADIFCCgEj5egGAAA=";
        var sevenZip = TempFile(".7z");
        var dest = TempDir();
        try
        {
            File.WriteAllBytes(sevenZip, Convert.FromBase64String(fixture));

            Extractor.Extract(sevenZip, dest, CancellationToken.None);

            File.ReadAllText(Path.Combine(dest, "a.txt")).Should().Be("hello");
            File.ReadAllText(Path.Combine(dest, "nested", "b.txt")).Should().Be("world!!");
            Directory.Exists(Path.Combine(dest, "tool-1.0.0")).Should().BeFalse();
        }
        finally
        {
            File.Delete(sevenZip);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "单文件可执行：未知格式但带 ELF/PE/脚本头时按原样落盘（mkcert/composer/frankenphp）")]
    public void RawExecutable_CopiedUnderGivenName()
    {
        var raw = TempFile(".bin");
        var dest = TempDir();
        try
        {
            File.WriteAllBytes(raw, [0x7F, (byte)'E', (byte)'L', (byte)'F', 0x02, 0x01, 0x01, 0x00, 0x00, 0x00]);

            Extractor.Extract(raw, dest, CancellationToken.None, "mytool");

            File.ReadAllBytes(Path.Combine(dest, "mytool")).Should().Equal(File.ReadAllBytes(raw));
        }
        finally
        {
            File.Delete(raw);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "单文件可执行：不像可执行文件的字节流仍必须报未知格式（不把 HTML 错误页当二进制）")]
    public void RawNonExecutable_StillUnknown()
    {
        var raw = TempFile(".bin");
        var dest = TempDir();
        try
        {
            File.WriteAllText(raw, "<html><body>rate limited</body></html>");

            var act = () => Extractor.Extract(raw, dest, CancellationToken.None, "rainbow");

            act.Should().Throw<InvalidOperationException>().WithMessage("*无法识别*");
        }
        finally
        {
            File.Delete(raw);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "未知格式：报错里带上文件头，便于判断拿到的是什么")]
    public void Unknown_ReportsMagic()
    {
        var other = TempFile(".dat");
        var dest = TempDir();
        try
        {
            File.WriteAllBytes(other, "NOTAZIP!"u8.ToArray());

            var act = () => Extractor.Extract(other, dest, CancellationToken.None);

            act.Should().Throw<InvalidOperationException>().WithMessage("*4E4F54415A4950*");
        }
        finally
        {
            File.Delete(other);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "zip 走同一入口仍然正常（分派不改变既有行为）")]
    public void Zip_StillWorksThroughDispatcher()
    {
        var zip = TempFile(".zip");
        var dest = TempDir();
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using var s = archive.CreateEntry("nginx-1.31.4/nginx.exe").Open();
                s.Write("bin"u8);
            }

            Extractor.Extract(zip, dest, CancellationToken.None);

            File.ReadAllText(Path.Combine(dest, "nginx.exe")).Should().Be("bin");
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "tar.gz：还原可执行位（Linux 上不还原就 Permission denied）")]
    public void TarGz_RestoresExecutableBit()
    {
        if (OperatingSystem.IsWindows())
            return; // Windows 无 Unix 权限位；这条只在 Linux CI 上有意义

        var gz = TempFile(".tar.gz");
        var dest = TempDir();
        try
        {
            WriteTarGz(gz, ("app-1.0.0/app", "bin", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));

            Extractor.Extract(gz, dest, CancellationToken.None);

            var mode = File.GetUnixFileMode(Path.Combine(dest, "app"));
            mode.HasFlag(UnixFileMode.UserExecute).Should().BeTrue();
        }
        finally
        {
            File.Delete(gz);
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
        }
    }
}
