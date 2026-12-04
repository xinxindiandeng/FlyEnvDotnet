using System.IO;
using System.Text.Json;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 路径配置（含「下载目录可配置」）。锁定三件事：
/// 1. 四级优先级 命令行 &gt; 环境变量 &gt; settings.json &gt; 默认；
/// 2. 相对路径按运行目录解析、绝对路径原样（用户两种写法都得能用）；
/// 3. <c>DownloadsDirPath</c> 只算不建 —— 只读命令/设置页看一眼不该在磁盘上留下目录。
/// </summary>
public sealed class PathConfigurationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "flyenv-paths-" + Guid.NewGuid().ToString("N"));

    public PathConfigurationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 句柄晚释放：残留无害，不掩盖断言失败。
        }
    }

    [Fact(DisplayName = "未配置 → 默认 <runpath>/downloads，来源=Default")]
    public void Default_UsesRunPathDownloads()
    {
        var paths = new PathConfiguration(_root);

        paths.DownloadsSource.Should().Be(DownloadsDirSource.Default);
        paths.DownloadsDirPath.Should().Be(Path.Combine(_root, "downloads"));
    }

    [Fact(DisplayName = "settings.json 相对路径 → 挂在运行目录下，来源=Settings")]
    public void Settings_RelativePath_ResolvesUnderRunPath()
    {
        WriteSettings("my-dl");

        var paths = new PathConfiguration(_root);

        paths.DownloadsSource.Should().Be(DownloadsDirSource.Settings);
        paths.DownloadsDirPath.Should().Be(Path.Combine(_root, "my-dl"));
    }

    [Fact(DisplayName = "settings.json 绝对路径 → 原样使用")]
    public void Settings_AbsolutePath_UsedAsIs()
    {
        var target = Path.Combine(Path.GetTempPath(), "flyenv-dl-absolute");
        WriteSettings(target);

        var paths = new PathConfiguration(_root);

        paths.DownloadsDirPath.Should().Be(target);
    }

    [Fact(DisplayName = "命令行 > settings.json（优先级不被设置文件盖掉）")]
    public void CommandLine_BeatsSettings()
    {
        WriteSettings("from-settings");

        var paths = new PathConfiguration(_root, "from-cli");

        paths.DownloadsSource.Should().Be(DownloadsDirSource.CommandLine);
        paths.DownloadsDirPath.Should().Be(Path.Combine(_root, "from-cli"));
    }

    [Fact(DisplayName = "settings.json 损坏 → 回落默认，不抛")]
    public void Settings_Corrupt_FallsBackToDefault()
    {
        File.WriteAllText(Path.Combine(_root, "settings.json"), "{ 这不是合法 JSON");

        var paths = new PathConfiguration(_root);

        paths.DownloadsSource.Should().Be(DownloadsDirSource.Default);
        paths.DownloadsDirPath.Should().Be(Path.Combine(_root, "downloads"));
    }

    [Fact(DisplayName = "settings.json 里 downloadsDir 为空串 → 视为未配置")]
    public void Settings_EmptyValue_TreatedAsUnset()
    {
        WriteSettings("");

        var paths = new PathConfiguration(_root);

        paths.DownloadsSource.Should().Be(DownloadsDirSource.Default);
    }

    [Fact(DisplayName = "DownloadsDirPath 只算路径：不创建目录（只读承诺）")]
    public void DownloadsDirPath_DoesNotCreateDirectory()
    {
        var paths = new PathConfiguration(_root);

        var path = paths.DownloadsDirPath;

        path.Should().Be(Path.Combine(_root, "downloads"));
        Directory.Exists(path).Should().BeFalse("只读命令看一眼目录，不该在磁盘上多出一个空目录");
    }

    [Fact(DisplayName = "DownloadsDir（访问即建）确实会创建目录")]
    public void DownloadsDir_CreatesDirectory()
    {
        var paths = new PathConfiguration(_root, "dl-created");

        var dir = paths.DownloadsDir;

        Directory.Exists(dir).Should().BeTrue();
        dir.Should().Be(Path.Combine(_root, "dl-created"));
    }

    // ---- 四级解析纯函数（不改进程环境变量，避免并行测试互相污染）----

    [Theory(DisplayName = "四级优先级：命令行 > 环境变量 > 设置 > 默认")]
    [InlineData("cli", "env", "settings", "cli", DownloadsDirSource.CommandLine)]
    [InlineData(null, "env", "settings", "env", DownloadsDirSource.Environment)]
    [InlineData(null, null, "settings", "settings", DownloadsDirSource.Settings)]
    [InlineData(null, null, null, null, DownloadsDirSource.Default)]
    [InlineData("  ", "", "  ", null, DownloadsDirSource.Default)] // 空白等同未配置
    public void ResolveDownloads_Precedence(
        string? cli, string? env, string? settings, string? expected, DownloadsDirSource source)
    {
        var (path, actual) = PathConfiguration.ResolveDownloads(cli, env, settings);

        path.Should().Be(expected);
        actual.Should().Be(source);
    }

    private void WriteSettings(string downloadsDir)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["downloadsDir"] = downloadsDir });
        File.WriteAllText(Path.Combine(_root, "settings.json"), json);
    }
}
