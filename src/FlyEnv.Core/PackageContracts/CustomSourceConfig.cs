using FlyEnv.Core.ExtensionContracts;

namespace FlyEnv.Core.PackageContracts;

/// <summary>
/// 自定义源配置（声明式，C2 / 验收清单 2）。
/// 由 Manifest 的 sources 字段提供；渲染与解析在 Infrastructure.CustomSource 完成。
/// </summary>
public sealed record CustomSourceConfig
{
    /// <summary>源唯一标识（"custom.&lt;name&gt;"）。</summary>
    public string SourceId { get; init; } = string.Empty;

    /// <summary>源种类（UrlTemplate/ManifestFile/LocalDir）。</summary>
    public PackageSourceKind Kind { get; init; }

    /// <summary>URL 模板（Kind=UrlTemplate 时有效，含 {app}{os}{arch}{libc}{version} 占位）。</summary>
    public string Template { get; init; } = string.Empty;

    /// <summary>清单文件路径（Kind=ManifestFile 时有效）。</summary>
    public string? ManifestPath { get; init; }

    /// <summary>本地目录（Kind=LocalDir 时有效；须为扩展授权目录，沙箱 fs 范围）。</summary>
    public string? LocalDir { get; init; }

    /// <summary>适用模块范围（app 规范名；空表示全部）。</summary>
    public IReadOnlyList<string> Scopes { get; init; } = Array.Empty<string>();

    /// <summary>显式版本列表（UrlTemplate/ManifestFile 用，避免远程枚举）。</summary>
    public IReadOnlyList<string> Versions { get; init; } = Array.Empty<string>();
}
