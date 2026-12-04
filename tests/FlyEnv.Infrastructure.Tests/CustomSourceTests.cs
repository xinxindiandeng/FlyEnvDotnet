using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Sources;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// CustomSource 契约测试：UrlTemplate 渲染+防注入、LocalDir 扫描、ManifestFile 读取、降级。
/// </summary>
public class CustomSourceTests
{
    private static PackageQuery QueryFor(string name) => PackageQuery.From(new ModuleFlag(name), new DefaultPlatformInfo());

    [Fact(DisplayName = "UrlTemplate：逐版本渲染且标识经 SanitizeTemplate 转义")]
    public async Task UrlTemplate_RendersAndSanitizes()
    {
        // 恶意的 app 名含空白与路径分隔符，渲染后必须被剔除（防注入验收坑）。
        var config = new CustomSourceConfig
        {
            SourceId = "custom.tpl",
            Kind = PackageSourceKind.UrlTemplate,
            Template = "https://cdn.example.com/{app}/{os}/{arch}/{version}.zip",
            Versions = ["8.2", "8.3"],
        };
        var source = new CustomSource(config);

        var items = await source.FetchVersionsAsync(QueryFor("ph p"), CancellationToken.None);

        items.Should().HaveCount(2);
        items.Should().OnlyContain(i => i.SourceId == "custom.tpl");
        // 注入字符被剔除：app 由 "ph p" 归约为 "php"，渲染 URL 不含空白。
        items.Should().OnlyContain(i => i.Url.Contains("php") && !i.Url.Contains(" "));
        items.Select(i => i.Version).Should().BeEquivalentTo(new[] { "8.2", "8.3" });
    }

    [Fact(DisplayName = "LocalDir：扫描 *.zip 生成 file:// 条目")]
    public async Task LocalDir_ScansZipFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "flyenv-custom-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(dir, "php-8.2.zip"), new byte[] { 1, 2, 3 });
            var config = new CustomSourceConfig
            {
                SourceId = "custom.local",
                Kind = PackageSourceKind.LocalDir,
                LocalDir = dir,
            };
            var source = new CustomSource(config);

            var items = await source.FetchVersionsAsync(QueryFor("php"), CancellationToken.None);

            items.Should().ContainSingle();
            items[0].Version.Should().Be("php-8.2");
            items[0].Url.Should().StartWith("file://");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact(DisplayName = "ManifestFile：读取本地清单 JSON")]
    public async Task ManifestFile_ReadsPackages()
    {
        var file = Path.Combine(Path.GetTempPath(), "flyenv-manifest-" + Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(file, "{\"packages\":[{\"url\":\"https://m/php-8.2.zip\",\"version\":\"8.2\",\"mVersion\":\"8.2.0\"}]}");
        try
        {
            var config = new CustomSourceConfig
            {
                SourceId = "custom.manifest",
                Kind = PackageSourceKind.ManifestFile,
                ManifestPath = file,
            };
            var source = new CustomSource(config);

            var items = await source.FetchVersionsAsync(QueryFor("php"), CancellationToken.None);

            items.Should().ContainSingle();
            items[0].Version.Should().Be("8.2");
            items[0].Url.Should().Be("https://m/php-8.2.zip");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact(DisplayName = "解析异常：降级为空列表，不抛")]
    public async Task MissingManifest_ReturnsEmpty()
    {
        var config = new CustomSourceConfig
        {
            SourceId = "custom.bad",
            Kind = PackageSourceKind.ManifestFile,
            ManifestPath = Path.Combine(Path.GetTempPath(), "not-exist-" + Guid.NewGuid().ToString("N") + ".json"),
        };
        var source = new CustomSource(config);

        var items = await source.FetchVersionsAsync(QueryFor("php"), CancellationToken.None);

        items.Should().BeEmpty();
    }
}
