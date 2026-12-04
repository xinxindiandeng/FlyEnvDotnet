using System.IO;
using System.Linq;
using System.Text.Json;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Infrastructure.Json;
using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Infrastructure.Sources;

/// <summary>
/// 自定义源（C2 / 验收清单 2）。
/// 支持 UrlTemplate（{app}{os}{arch}{libc}{version} 渲染 + 转义）、
/// ManifestFile（本地清单 JSON）、LocalDir（扫描目录）；
/// 解析失败返回空列表（不抛，上层 failover）。
/// </summary>
public sealed class CustomSource : IPackageSource
{
    private readonly CustomSourceConfig _config;

    /// <summary>构造自定义源。</summary>
    /// <param name="config">自定义源配置（声明式）。</param>
    public CustomSource(CustomSourceConfig config) => _config = config;

    /// <inheritdoc />
    public string SourceId => _config.SourceId;

    /// <inheritdoc />
    public PackageSourceKind Kind => _config.Kind;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
    {
        try
        {
            return _config.Kind switch
            {
                PackageSourceKind.UrlTemplate => RenderTemplate(query),
                PackageSourceKind.ManifestFile => await ReadManifestAsync(ct).ConfigureAwait(false),
                PackageSourceKind.LocalDir => ReadLocalDir(query),
                _ => Array.Empty<OnlineVersionItem>(),
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Array.Empty<OnlineVersionItem>(); } // 降级：空列表
    }

    // 逐版本渲染模板；标识经 SanitizeTemplate 转义防注入（验收常见坑）。
    private IReadOnlyList<OnlineVersionItem> RenderTemplate(PackageQuery query)
    {
        var tokens = new Dictionary<string, string>
        {
            ["app"] = SanitizeTemplate.Sanitize(query.App.Name),
            ["os"] = SanitizeTemplate.Sanitize(PlatformTokens.OsToken(query.Os)),
            ["arch"] = SanitizeTemplate.Sanitize(query.Arch),
            ["libc"] = SanitizeTemplate.Sanitize(query.Libc),
        };

        var items = new List<OnlineVersionItem>(_config.Versions.Count);
        foreach (var version in _config.Versions)
        {
            var v = SanitizeTemplate.Sanitize(version);
            tokens["version"] = v;
            items.Add(new OnlineVersionItem { Url = Render(_config.Template, tokens), Version = v, SourceId = SourceId });
        }

        return items;
    }

    // 仅做 {key} 字面替换；未提供占位符保留原样（fail-closed 不抛）。
    private static string Render(string template, Dictionary<string, string> tokens)
    {
        var result = template;
        foreach (var (key, value) in tokens)
            result = result.Replace("{" + key + "}", value);
        return result;
    }

    private async Task<IReadOnlyList<OnlineVersionItem>> ReadManifestAsync(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_config.ManifestPath) || !File.Exists(_config.ManifestPath))
            return Array.Empty<OnlineVersionItem>();

        await using var fs = File.OpenRead(_config.ManifestPath);
        var doc = await JsonSerializer.DeserializeAsync<LocalManifest>(fs, InfrastructureJsonContext.Default.LocalManifest, ct).ConfigureAwait(false);
        if (doc?.Packages is null)
            return Array.Empty<OnlineVersionItem>();

        return doc.Packages
            .Select(p => new OnlineVersionItem { Url = p.Url, Version = p.Version, MVersion = p.MVersion, SourceId = SourceId })
            .ToArray();
    }

    // 扫描 *.zip；版本取文件名（去扩展名），Url 用 file:// 绝对路径（沙箱 fs 范围约束）。
    // 按 app 前缀过滤：仅列出「文件名以当前模块名开头」的包，避免 downloads 目录多模块混放串页。
    private IReadOnlyList<OnlineVersionItem> ReadLocalDir(PackageQuery query)
    {
        if (string.IsNullOrEmpty(_config.LocalDir) || !Directory.Exists(_config.LocalDir))
        {
            TraceDebug($"[pkg][local:{_config.SourceId}] dir missing/empty path={_config.LocalDir}");
            return Array.Empty<OnlineVersionItem>();
        }

        var items = Directory.EnumerateFiles(_config.LocalDir, PackageFileConventions.ZipSearchPattern, SearchOption.TopDirectoryOnly)
            .Where(p => Path.GetFileNameWithoutExtension(p).StartsWith(query.App.Name, StringComparison.OrdinalIgnoreCase))
            .Select(p => new OnlineVersionItem
            {
                Url = PackageFileConventions.FileUriScheme + Path.GetFullPath(p),
                Version = Path.GetFileNameWithoutExtension(p),
                SourceId = SourceId,
            })
            .ToArray();
        TraceDebug($"[pkg][local:{_config.SourceId}] scanned dir={_config.LocalDir} app={query.App.Name} matches={items.Length}");
        return items;
    }

    // 预编译方式：仅 DEBUG 构建编译（Release 调用点被剔除，零运行时开销）。
    [System.Diagnostics.Conditional("DEBUG")]
    private static void TraceDebug(string message) => Serilog.Log.Debug("{Msg}", message);
}
