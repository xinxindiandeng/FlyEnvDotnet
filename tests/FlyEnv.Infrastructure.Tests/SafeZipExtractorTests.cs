using System.IO.Compression;
using FlyEnv.Infrastructure.Compression;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// SafeZipExtractor 契约测试：正常解压、zip-slip 拦截（fail-closed）。
/// </summary>
public class SafeZipExtractorTests
{
    private static readonly SafeZipExtractor Extractor = new();

    // 写入压缩包条目：流必须释放，否则下一个条目创建报 "still open"（ZipArchive 约定）。
    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(System.Text.Encoding.UTF8.GetBytes(content));
    }

    [Fact(DisplayName = "正常 zip：文件解压到目标目录")]
    public void Extract_ValidZip_WritesFile()
    {
        var zip = Path.Combine(Path.GetTempPath(), "flyenv-zip-" + Guid.NewGuid().ToString("N") + ".zip");
        var dest = Path.Combine(Path.GetTempPath(), "flyenv-unzip-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                archive.CreateEntry("ok.txt").Open().Write(System.Text.Encoding.UTF8.GetBytes("hi"));

            Extractor.Extract(zip, dest, CancellationToken.None);

            File.ReadAllText(Path.Combine(dest, "ok.txt")).Should().Be("hi");
        }
        finally
        {
            File.Delete(zip);
            Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "单一顶层目录的 zip：剥离包裹目录拍平到目标目录（对齐 binLayout {root}/...）")]
    public void Extract_SingleWrapperFolder_Flattens()
    {
        var zip = Path.Combine(Path.GetTempPath(), "flyenv-wrap-" + Guid.NewGuid().ToString("N") + ".zip");
        var dest = Path.Combine(Path.GetTempPath(), "flyenv-wrapout-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "nginx-1.31.4/nginx.exe", "bin");
                WriteEntry(archive, "nginx-1.31.4/conf/nginx.conf", "cfg");
            }

            Extractor.Extract(zip, dest, CancellationToken.None);

            // 拍平后直接落在目标根/conf 下，{root}/nginx.exe 与 {root}/conf/nginx.conf 可命中。
            File.ReadAllText(Path.Combine(dest, "nginx.exe")).Should().Be("bin");
            File.ReadAllText(Path.Combine(dest, "conf", "nginx.conf")).Should().Be("cfg");
            Directory.Exists(Path.Combine(dest, "nginx-1.31.4")).Should().BeFalse();
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(dest))
                Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "包裹目录自身也有目录条目（nginx-1.28.3/）：不得被自己的 zip-slip 判据拦下")]
    public void Extract_WrapperFolderOwnEntry_DoesNotThrow()
    {
        // 真实官方包（nginx 1.28.3 win64）里除了 nginx-1.28.3/nginx.exe 之类文件条目，
        // 还带一条裸的目录条目 nginx-1.28.3/ 本身。剥离包裹层后该条目相对名为空字符串，
        // 归一化后正好等于目标目录（无尾分隔符），会被 StartsWith(前缀含尾分隔符) 误判为逃逸。
        var zip = Path.Combine(Path.GetTempPath(), "flyenv-wrapdir-" + Guid.NewGuid().ToString("N") + ".zip");
        var dest = Path.Combine(Path.GetTempPath(), "flyenv-wrapdirout-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                archive.CreateEntry("nginx-1.28.3/"); // 目录条目：以 / 结尾、内容为空
                WriteEntry(archive, "nginx-1.28.3/nginx.exe", "bin");
            }

            var act = () => Extractor.Extract(zip, dest, CancellationToken.None);

            act.Should().NotThrow();
            File.ReadAllText(Path.Combine(dest, "nginx.exe")).Should().Be("bin");
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(dest))
                Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "存在多个顶层目录或顶层文件时：不拍平，保留原始层级")]
    public void Extract_MultipleTopLevels_Preserves()
    {
        var zip = Path.Combine(Path.GetTempPath(), "flyenv-multi-" + Guid.NewGuid().ToString("N") + ".zip");
        var dest = Path.Combine(Path.GetTempPath(), "flyenv-multiout-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "a/bin", "a");
                WriteEntry(archive, "b/bin", "b");
            }

            Extractor.Extract(zip, dest, CancellationToken.None);

            File.ReadAllText(Path.Combine(dest, "a", "bin")).Should().Be("a");
            File.ReadAllText(Path.Combine(dest, "b", "bin")).Should().Be("b");
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(dest))
                Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "内容结构顶层（bin/、pgsql/）不拍平：保持真实层级供 binLayout 命中")]
    public void Extract_ContentTopDir_Preserves()
    {
        var zip = Path.Combine(Path.GetTempPath(), "flyenv-content-" + Guid.NewGuid().ToString("N") + ".zip");
        var dest = Path.Combine(Path.GetTempPath(), "flyenv-contentout-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "bin/redis-server", "server");
                WriteEntry(archive, "pgsql/bin/pg_ctl", "ctl");
            }

            Extractor.Extract(zip, dest, CancellationToken.None);

            // 唯一顶层目录 bin/、pgsql/ 均非版本包裹层 → 保留原始层级。
            File.ReadAllText(Path.Combine(dest, "bin", "redis-server")).Should().Be("server");
            File.ReadAllText(Path.Combine(dest, "pgsql", "bin", "pg_ctl")).Should().Be("ctl");
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(dest))
                Directory.Delete(dest, recursive: true);
        }
    }

    [Fact(DisplayName = "zip-slip：逃逸条目抛出 InvalidOperationException（fail-closed）")]
    public void Extract_ZipSlip_Throws()
    {
        var zip = Path.Combine(Path.GetTempPath(), "flyenv-slip-" + Guid.NewGuid().ToString("N") + ".zip");
        var dest = Path.Combine(Path.GetTempPath(), "flyenv-slipout-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                archive.CreateEntry("../../evil.txt").Open().Write(System.Text.Encoding.UTF8.GetBytes("x"));

            var act = () => Extractor.Extract(zip, dest, CancellationToken.None);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*zip-slip*");
        }
        finally
        {
            File.Delete(zip);
            Directory.Delete(dest, recursive: true);
        }
    }

    [Theory(DisplayName = "Unix 权限位：从 zip 外部属性高 16 位解析出 rwx（未记录则返回 null）")]
    [InlineData(0x81ED << 16, (int)UnixFileMode.UserRead | (int)UnixFileMode.UserWrite | (int)UnixFileMode.UserExecute
        | (int)UnixFileMode.GroupRead | (int)UnixFileMode.GroupExecute
        | (int)UnixFileMode.OtherRead | (int)UnixFileMode.OtherExecute)] // 0o100755
    [InlineData(0x81A4 << 16, (int)UnixFileMode.UserRead | (int)UnixFileMode.UserWrite
        | (int)UnixFileMode.GroupRead | (int)UnixFileMode.OtherRead)] // 0o100644
    [InlineData(0, 0)] // Windows 打的包：没有记录 → null
    public void ParseUnixMode_ReadsModeFromExternalAttributes(int externalAttributes, int expected)
    {
        // 判据：只有记录了权限才还原。若把"未记录"也当成 0 去 chmod，
        // 会把 Windows 打的包里的可执行文件变成 000（谁都执行不了），比不还原更糟。
        var mode = SafeZipExtractor.ParseUnixMode(externalAttributes);

        if (expected == 0)
            mode.Should().BeNull();
        else
            ((int)mode!.Value).Should().Be(expected);
    }
}
