using FlyEnv.Core.Localization;

namespace FlyEnv.Infrastructure;

/// <summary>
/// 包文件处理约定与错误文案字典（集中维护，避免散落硬编码）。
/// 下载/解压/自定义源共用的文件模式、URI 方案为协议/结构值（保持 const）；
/// 错误文案为本地化文本（经 Core StringCatalog 取用，i18n 就绪）。
/// </summary>
public static class PackageFileConventions
{
    static PackageFileConventions()
    {
        // 包文件错误文案（i18n 就绪：追加其它 culture 的 Register 即可多语言）。
        StringCatalog.Register("infra.package.httpError", "HTTP {0}");
        StringCatalog.Register("infra.package.sha256Mismatch", "SHA256 校验失败");
        StringCatalog.Register("infra.package.localSourceMissing", "本地源文件不存在");
        StringCatalog.Register("infra.package.zipSlip", "zip-slip 拦截：{0}");
    }

    /// <summary>自定义源本地目录扫描的压缩包模式。</summary>
    public const string ZipSearchPattern = "*.zip";

    /// <summary>本地文件源 URI 方案（LocalDir 生成 file:// 地址，下载走本地拷贝）。</summary>
    public const string FileUriScheme = "file://";

    /// <summary>下载临时文件后缀（断点续传 + 失败清理）。</summary>
    public const string PartTempSuffix = ".part";

    /// <summary>HTTP JSON 媒体类型（OneEnv 接口请求头）。</summary>
    public const string JsonMediaType = "application/json";

    /// <summary>文件名派生失败时的回退文件名（防路径注入兜底）。</summary>
    public const string DefaultPackageName = "package";

    /// <summary>HTTP 非 2xx 错误描述模板（{0}=状态码）。</summary>
    public static string HttpErrorFormat => StringCatalog.Get("infra.package.httpError");

    /// <summary>SHA256 校验失败描述。</summary>
    public static string Sha256Mismatch => StringCatalog.Get("infra.package.sha256Mismatch");

    /// <summary>本地源文件不存在描述。</summary>
    public static string LocalSourceMissing => StringCatalog.Get("infra.package.localSourceMissing");

    /// <summary>zip-slip 拦截错误模板（{0}=恶意条目名）。</summary>
    public static string ZipSlipError => StringCatalog.Get("infra.package.zipSlip");
}
