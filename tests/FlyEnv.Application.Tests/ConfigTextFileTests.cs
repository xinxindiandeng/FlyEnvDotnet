using System.IO;
using System.Text;
using FluentAssertions;
using FlyEnv.Application.TextFiles;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 配置文件读写（E-1 配置图形化编辑的数据面）：
/// 编码/BOM/行尾识别、写回保真、原子写 + 备份、大小与编码护栏。
/// 核心命题：**编辑一个文件不该悄悄改变它的字节布局**（编码、BOM、行尾都不能被"顺手改成 UTF-8 + LF"）。
/// </summary>
public class ConfigTextFileTests : IDisposable
{
    [Fact]
    public async Task Read_detects_crlf_and_utf8_without_bom()
    {
        var path = WriteTemp("app.conf", "listen=80\r\nport=443\r\n");

        var snapshot = await ConfigTextFile.ReadAsync(path);

        snapshot.HasBom.Should().BeFalse();
        snapshot.NewLine.Should().Be("\r\n");
        snapshot.Encoding.WebName.Should().Be("utf-8");
        // 编辑器内部统一 \n，写回时再还原。
        snapshot.Text.Should().Be("listen=80\nport=443\n");
        snapshot.HadInvalidBytes.Should().BeFalse();
        snapshot.CanSave.Should().BeTrue();
    }

    [Fact]
    public async Task Read_keeps_bom_and_lf()
    {
        var path = Path.Combine(NewDir(), "notes.txt");
        var bytes = new UTF8Encoding(true).GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("a\nb\n"))
            .ToArray();
        await File.WriteAllBytesAsync(path, bytes);

        var snapshot = await ConfigTextFile.ReadAsync(path);

        snapshot.HasBom.Should().BeTrue();
        snapshot.NewLine.Should().Be("\n");
        snapshot.Text.Should().Be("a\nb\n");
    }

    [Fact]
    public async Task Write_restores_crlf_and_keeps_bom()
    {
        var path = Path.Combine(NewDir(), "bom.conf");
        var bytes = new UTF8Encoding(true).GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("k=1\r\nk=2\r\n"))
            .ToArray();
        await File.WriteAllBytesAsync(path, bytes);

        var snapshot = await ConfigTextFile.ReadAsync(path);
        // 编辑器里改一行（行尾仍是 \n）。
        await ConfigTextFile.WriteAsync(snapshot, "k=1\nk=99\n");

        var raw = await File.ReadAllBytesAsync(path);
        raw.Take(3).ToArray().Should().Equal(new byte[] { 0xEF, 0xBB, 0xBF }, "BOM 必须保留");
        var text = Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        text.Should().Be("k=1\r\nk=99\r\n");
    }

    [Fact]
    public async Task Write_creates_single_backup_of_previous_content()
    {
        var path = WriteTemp("svc.ini", "[a]\nx=1\n");

        var snapshot = await ConfigTextFile.ReadAsync(path);
        await ConfigTextFile.WriteAsync(snapshot, "[a]\nx=2\n");
        await ConfigTextFile.WriteAsync(
            await ConfigTextFile.ReadAsync(path),
            "[a]\nx=3\n");

        var backup = path + ConfigTextFile.BackupSuffix;
        File.Exists(backup).Should().BeTrue();
        // 备份是"上一次保存前"的内容，只留一份（不累积）。
        (await File.ReadAllTextAsync(backup)).Should().Contain("x=2");
    }

    [Fact]
    public async Task Write_leaves_no_temp_file()
    {
        var path = WriteTemp("t.conf", "v=1\n");
        var snapshot = await ConfigTextFile.ReadAsync(path);

        await ConfigTextFile.WriteAsync(snapshot, "v=2\n");

        File.Exists(path + ".tmp").Should().BeFalse();
        (await File.ReadAllTextAsync(path)).Should().Be("v=2\n");
    }

    [Fact]
    public async Task Too_large_file_is_not_loaded_and_cannot_be_saved()
    {
        var dir = NewDir();
        var path = Path.Combine(dir, "big.log");
        await File.WriteAllBytesAsync(path, new byte[ConfigTextFile.MaxBytes + 16]);

        var snapshot = await ConfigTextFile.ReadAsync(path);

        snapshot.TooLarge.Should().BeTrue();
        snapshot.Text.Should().BeEmpty();
        snapshot.CanEdit.Should().BeFalse();
        snapshot.CanSave.Should().BeFalse();
        snapshot.ByteLength.Should().Be(ConfigTextFile.MaxBytes + 16);
    }

    [Fact]
    public async Task Non_utf8_bytes_mark_snapshot_as_not_savable()
    {
        var dir = NewDir();
        var path = Path.Combine(dir, "gbk.conf");
        // GBK 的「中文」= D6 D0 CE C4，不是合法 UTF-8 序列。
        await File.WriteAllBytesAsync(path, new byte[] { 0xD6, 0xD0, 0xCE, 0xC4 });

        var snapshot = await ConfigTextFile.ReadAsync(path);

        snapshot.HadInvalidBytes.Should().BeTrue();
        snapshot.CanSave.Should().BeFalse("按 UTF-8 读已丢字符，写回会把配置写坏");
    }

    [Fact]
    public async Task Missing_file_throws_FileNotFound()
    {
        var path = Path.Combine(NewDir(), "absent.conf");

        var act = async () => await ConfigTextFile.ReadAsync(path);

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public void IsDirty_ignores_line_ending_differences()
    {
        var snapshot = new ConfigFileSnapshot { Text = "a\nb\n" };

        ConfigTextFile.IsDirty(snapshot, "a\r\nb\r\n").Should().BeFalse();
        ConfigTextFile.IsDirty(snapshot, "a\nb").Should().BeTrue();
        ConfigTextFile.IsDirty(null, "whatever").Should().BeFalse();
    }

    [Theory]
    [InlineData("a.json", ConfigSyntax.Json)]
    [InlineData("a.jsonc", ConfigSyntax.Json)]
    [InlineData("php.ini", ConfigSyntax.Ini)]
    [InlineData("app.conf", ConfigSyntax.Ini)]
    [InlineData("docker.yaml", ConfigSyntax.Yaml)]
    [InlineData("pom.xml", ConfigSyntax.Xml)]
    [InlineData("run.sh", ConfigSyntax.Script)]
    [InlineData("app.log", ConfigSyntax.Log)]
    [InlineData("LICENSE", ConfigSyntax.Plain)]
    public void DetectSyntax_maps_by_extension(string file, ConfigSyntax expected)
    {
        ConfigTextFile.DetectSyntax("/etc/" + file).Should().Be(expected);
    }

    [Fact]
    public void Describe_reports_size_encoding_newline_and_syntax()
    {
        var snapshot = new ConfigFileSnapshot
        {
            ByteLength = 1536,
            Encoding = new UTF8Encoding(false),
            HasBom = false,
            NewLine = "\r\n",
            Syntax = ConfigSyntax.Json,
        };

        var text = ConfigTextFile.Describe(snapshot);

        text.Should().Contain("1.5 KB").And.Contain("utf-8").And.Contain("CRLF").And.Contain("Json");
    }

    [Theory]
    [InlineData(12, "12 B")]
    [InlineData(2048, "2.0 KB")]
    [InlineData(3L * 1024 * 1024, "3.0 MB")]
    public void FormatSize_is_human_readable(long bytes, string expected)
    {
        ConfigTextFile.FormatSize(bytes).Should().Be(expected);
    }

    private string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "flyenv-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    private string WriteTemp(string name, string content)
    {
        var path = Path.Combine(NewDir(), name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    // 本用例建的临时目录：进 IDisposable 统一删。
    // 以前每个用例建一个 flyenv-cfg-* 目录且从不删除 —— 一次全量测试就留 48 个（2026-12-03 实测）。
    private readonly List<string> _dirs = new();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // 句柄晚释放：残留无害，不掩盖断言失败。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
        _dirs.Clear();
    }
}
