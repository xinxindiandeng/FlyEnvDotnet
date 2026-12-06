using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Infrastructure.Sources;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// sources.json 备用源加载：合法条目全部转换、相对路径按文件目录解析、
/// 配置错误只警告不抛、禁止冒充 builtin. 标识。
/// </summary>
public sealed class SourceFileLoaderTests : IDisposable
{
    private readonly string _dir;

    public SourceFileLoaderTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "srcfile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string WriteConfig(string json)
    {
        var path = Path.Combine(_dir, SourceFileLoader.FileName);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact(DisplayName = "合法条目：三种 Kind 全部加载，相对路径按 sources.json 目录解析")]
    public void Load_ValidEntries_ResolvesRelativePaths()
    {
        var path = WriteConfig("""
        {
          "sources": [
            { "sourceId": "custom.mirror", "kind": "UrlTemplate",
              "template": "https://mirror.example/{app}/{version}.zip",
              "versions": ["1.0"], "scopes": ["nginx"] },
            { "sourceId": "custom.offline", "kind": "ManifestFile", "manifestPath": "offline.json" },
            { "sourceId": "custom.dl", "kind": "LocalDir", "localDir": "downloads" }
          ]
        }
        """);

        var sources = SourceFileLoader.Load(path, out var warning);

        warning.Should().BeNull();
        sources.Should().HaveCount(3);
        sources[0].Kind.Should().Be(PackageSourceKind.UrlTemplate);
        sources[0].Template.Should().Contain("{app}");
        sources[0].Scopes.Should().Equal("nginx");
        sources[1].ManifestPath.Should().Be(Path.Combine(_dir, "offline.json"));
        sources[2].LocalDir.Should().Be(Path.Combine(_dir, "downloads"));
    }

    [Fact(DisplayName = "配置错误：未知 Kind 与冒充 builtin 的标识被跳过并汇总为警告")]
    public void Load_InvalidEntries_SkippedWithWarning()
    {
        var path = WriteConfig("""
        {
          "sources": [
            { "sourceId": "custom.good", "kind": "LocalDir", "localDir": "downloads" },
            { "sourceId": "custom.bad", "kind": "NotAKind", "localDir": "x" },
            { "sourceId": "builtin.spoof", "kind": "LocalDir", "localDir": "evil" }
          ]
        }
        """);

        var sources = SourceFileLoader.Load(path, out var warning);

        sources.Should().ContainSingle().Which.SourceId.Should().Be("custom.good");
        warning.Should().Contain("未知").And.Contain("builtin");
    }

    [Fact(DisplayName = "文件缺失或 JSON 畸形：返回空列表，不抛")]
    public void Load_MissingOrBroken_ReturnsEmpty()
    {
        SourceFileLoader.Load(Path.Combine(_dir, "nope.json"), out var missingWarning).Should().BeEmpty();
        missingWarning.Should().BeNull("配置不存在是正常路径");

        var broken = WriteConfig("{ not json");
        SourceFileLoader.Load(broken, out var brokenWarning).Should().BeEmpty();
        brokenWarning.Should().Contain("解析失败");
    }
}
