using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 敏感文件权限测试（0600 / 0700）。
///
/// <para>这些断言在 Windows 上是**结构性空转**：<see cref="SecureFile"/> 在 Windows 上刻意
/// 什么都不做（%LOCALAPPDATA% 已按用户隔离），所以权限断言被跳过，只验证"不抛异常、内容正确"。
/// 真正的权限位由 Linux CI 腿验证——这也是为什么这套用例要写出来：
/// 权限这种东西"看起来对了"没有任何意义，只有实测 mode 才算证据。</para>
/// </summary>
public class SecureFileTests
{
    private static string TempPath(string suffix)
        => Path.Combine(Path.GetTempPath(), "flyenv-secure-" + Guid.NewGuid().ToString("N") + suffix);

    private static readonly UnixFileMode ExpectedFile =
        UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly UnixFileMode ExpectedDir =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    [Fact(DisplayName = "WriteAllText：Unix 下新文件就是 0600（无先 0644 的窗口期）")]
    public void WriteAllText_CreatesFileWith0600()
    {
        var path = TempPath(".txt");
        try
        {
            SecureFile.WriteAllText(path, "hello");
            File.ReadAllText(path).Should().Be("hello");

            var mode = SecureFile.TryGetUnixMode(path);
            if (mode is null)
            {
                // Windows：SecureFile 不碰权限，仅确认文件可读（上面已断言）。
                return;
            }
            mode.Value.Should().Be(ExpectedFile);
        }
        finally { TryDelete(path); }
    }

    [Fact(DisplayName = "WriteAllText：覆盖已存在的 0644 老文件 → 权限被收紧到 0600")]
    public void WriteAllText_RestrictsPreexistingLooseFile()
    {
        var path = TempPath(".txt");
        try
        {
            // 模拟"升级前留下的宽权限文件"：先自己建一个 0644。
            File.WriteAllText(path, "old");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite
                    | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            SecureFile.WriteAllText(path, "new");

            File.ReadAllText(path).Should().Be("new");
            var mode = SecureFile.TryGetUnixMode(path);
            if (mode is null)
                return;
            mode.Value.Should().Be(ExpectedFile);
        }
        finally { TryDelete(path); }
    }

    [Fact(DisplayName = "AppendLineAsync：多次追加保持顺序与换行，权限始终 0600")]
    public async Task AppendLineAsync_AppendsInOrderWith0600()
    {
        var path = TempPath(".jsonl");
        try
        {
            await SecureFile.AppendLineAsync(path, "one", CancellationToken.None);
            await SecureFile.AppendLineAsync(path, "two", CancellationToken.None);

            File.ReadAllLines(path).Should().Equal("one", "two");

            var mode = SecureFile.TryGetUnixMode(path);
            if (mode is null)
                return;
            mode.Value.Should().Be(ExpectedFile);
        }
        finally { TryDelete(path); }
    }

    [Fact(DisplayName = "EnsurePrivateDirectory：Unix 下目录为 0700（同机其他用户无法进入）")]
    public void EnsurePrivateDirectory_Creates0700()
    {
        var dir = TempPath("");
        try
        {
            SecureFile.EnsurePrivateDirectory(dir);
            Directory.Exists(dir).Should().BeTrue();

            if (OperatingSystem.IsWindows())
                return;

            File.GetUnixFileMode(dir).Should().Be(ExpectedDir);
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact(DisplayName = "EnsurePrivateDirectory：幂等（重复调用不抛，权限仍 0700）")]
    public void EnsurePrivateDirectory_IsIdempotent()
    {
        var dir = TempPath("");
        try
        {
            SecureFile.EnsurePrivateDirectory(dir);
            SecureFile.EnsurePrivateDirectory(dir);
            Directory.Exists(dir).Should().BeTrue();
            if (!OperatingSystem.IsWindows())
                File.GetUnixFileMode(dir).Should().Be(ExpectedDir);
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact(DisplayName = "父目录不存在时自动创建（否则首次写日志就失败）")]
    public void WriteAllText_CreatesParentDirectory()
    {
        var root = TempPath("");
        var path = Path.Combine(root, "nested", "deep", "a.jsonl");
        try
        {
            SecureFile.WriteAllText(path, "x");
            File.Exists(path).Should().BeTrue();
        }
        finally { TryDeleteDir(root); }
    }

    [Fact(DisplayName = "RestrictFile：文件不存在时静默返回（不抛）")]
    public void RestrictFile_MissingFile_DoesNotThrow()
        => FluentActions.Invoking(() => SecureFile.RestrictFile(TempPath(".nope"))).Should().NotThrow();

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }
}
