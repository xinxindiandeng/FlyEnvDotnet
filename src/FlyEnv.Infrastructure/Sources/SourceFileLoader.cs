using System.Text.Json;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Json;

namespace FlyEnv.Infrastructure.Sources;

/// <summary>
/// 运行目录 <c>sources.json</c> 加载器：用户声明式配置备用源（无需改代码/重编译）。
///
/// 为什么需要：内置 OneEnv 聚合接口是第三方单点，一旦不可达，商店只剩「本地目录」一条路。
/// 用户/企业可以在这里挂自建镜像、离线清单或本地包目录，作为备用源参与正常的
/// 「多源合并去重」链路（SourceRegistry），不用等官方接口恢复。
///
/// 文件格式（示例）：
/// <code>
/// {
///   "sources": [
///     { "sourceId": "custom.mirror", "kind": "UrlTemplate",
///       "template": "https://mirror.example.com/{app}/{os}/{arch}/{version}.zip",
///       "versions": ["1.28.3"], "scopes": ["nginx"] },
///     { "sourceId": "custom.offline", "kind": "ManifestFile",
///       "manifestPath": "offline-packages.json" },
///     { "sourceId": "custom.downloads", "kind": "LocalDir", "localDir": "downloads" }
///   ]
/// }
/// </code>
///
/// 约束：未知 Kind / 缺必填字段的条目跳过并记录警告（配置错误不应拖垮启动）；
/// 源标识禁止冒充 <c>builtin.</c>（避免不受信内容被当作官方源免确认安装）；
/// 相对路径按 sources.json 所在目录解析。
/// </summary>
public static class SourceFileLoader
{
    /// <summary>配置文件约定名（位于运行目录根）。</summary>
    public const string FileName = "sources.json";

    /// <summary>读取并校验源配置。</summary>
    /// <param name="path">sources.json 绝对路径（不存在=空列表，不报错）。</param>
    /// <param name="warning">解析警告（无问题为 null）。</param>
    /// <returns>可注册的自定义源配置。</returns>
    public static IReadOnlyList<CustomSourceConfig> Load(string path, out string? warning)
    {
        warning = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Array.Empty<CustomSourceConfig>();

        SourceFileModel? model;
        try
        {
            using var stream = File.OpenRead(path);
            model = JsonSerializer.Deserialize(stream, InfrastructureJsonContext.Default.SourceFileModel);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warning = $"sources.json 解析失败（{ex.Message}），已忽略";
            return Array.Empty<CustomSourceConfig>();
        }

        if (model?.Sources is null or { Count: 0 })
            return Array.Empty<CustomSourceConfig>();

        var baseDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        var result = new List<CustomSourceConfig>(model.Sources.Count);
        var problems = new List<string>();

        for (var i = 0; i < model.Sources.Count; i++)
        {
            var entry = model.Sources[i];
            var sourceId = NormalizeSourceId(entry.SourceId, i);
            if (sourceId is null)
            {
                problems.Add($"第 {i + 1} 条源标识不能以 builtin. 开头（内置源标识受信，自定义源不得冒充）");
                continue;
            }

            if (!TryParseKind(entry.Kind, out var kind))
            {
                problems.Add($"{sourceId}: 未知 kind '{entry.Kind}'");
                continue;
            }

            var config = Build(sourceId, kind, entry, baseDir, out var error);
            if (config is null)
                problems.Add($"{sourceId}: {error}");
            else
                result.Add(config);
        }

        if (problems.Count > 0)
            warning = string.Join("；", problems);

        return result;
    }

    private static CustomSourceConfig? Build(
        string sourceId, PackageSourceKind kind, SourceFileEntry entry, string baseDir, out string? error)
    {
        error = null;
        switch (kind)
        {
            case PackageSourceKind.UrlTemplate:
                if (string.IsNullOrWhiteSpace(entry.Template))
                {
                    error = "UrlTemplate 缺少 template";
                    return null;
                }
                return new CustomSourceConfig
                {
                    SourceId = sourceId,
                    Kind = kind,
                    Template = entry.Template,
                    Versions = entry.Versions ?? Array.Empty<string>(),
                    Scopes = entry.Scopes ?? Array.Empty<string>(),
                };

            case PackageSourceKind.ManifestFile:
                if (string.IsNullOrWhiteSpace(entry.ManifestPath))
                {
                    error = "ManifestFile 缺少 manifestPath";
                    return null;
                }
                return new CustomSourceConfig
                {
                    SourceId = sourceId,
                    Kind = kind,
                    ManifestPath = ResolvePath(baseDir, entry.ManifestPath),
                    Scopes = entry.Scopes ?? Array.Empty<string>(),
                };

            case PackageSourceKind.LocalDir:
                if (string.IsNullOrWhiteSpace(entry.LocalDir))
                {
                    error = "LocalDir 缺少 localDir";
                    return null;
                }
                return new CustomSourceConfig
                {
                    SourceId = sourceId,
                    Kind = kind,
                    LocalDir = ResolvePath(baseDir, entry.LocalDir),
                    Scopes = entry.Scopes ?? Array.Empty<string>(),
                };

            default:
                error = $"sources.json 不支持 kind {kind}";
                return null;
        }
    }

    // 标识缺省为 custom.source<N>；显式 builtin.* 一律拒绝（返回 null）。
    private static string? NormalizeSourceId(string? raw, int index)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return PackageConventions.SourceIdPrefixCustom + "source" + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        var trimmed = raw.Trim();
        if (trimmed.StartsWith(PackageConventions.SourceIdPrefixBuiltin, StringComparison.OrdinalIgnoreCase))
            return null;
        return trimmed;
    }

    private static bool TryParseKind(string? raw, out PackageSourceKind kind)
    {
        kind = PackageSourceKind.ManifestFile;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        return Enum.TryParse(raw.Trim(), ignoreCase: true, out kind)
               && kind is PackageSourceKind.UrlTemplate or PackageSourceKind.ManifestFile or PackageSourceKind.LocalDir;
    }

    // 相对路径按配置文件所在目录解析（用户把 sources.json 和离线包放一起即可整体搬迁）。
    private static string ResolvePath(string baseDir, string path)
        => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(baseDir, path));
}
