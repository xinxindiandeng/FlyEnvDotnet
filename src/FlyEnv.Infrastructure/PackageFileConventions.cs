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
        StringCatalog.Register("infra.package.sha256Missing", "源未提供 SHA256，已拒绝未校验的下载");
        StringCatalog.Register("infra.package.localSourceMissing", "本地源文件不存在");
        StringCatalog.Register("infra.package.zipSlip", "zip-slip 拦截：{0}");
        // 解压边界：条目数与解压后总量都要有上限，否则一个几百 KB 的压缩炸弹
        // 就能把 runner 的磁盘写满（全量遍历时写满磁盘会连带后续步骤一起离奇失败）。
        StringCatalog.Register("infra.package.archiveTooManyEntries", "安装包条目数超过上限（{0}）");
        StringCatalog.Register("infra.package.archiveTooLarge", "安装包解压后超过大小上限（{0} 字节）");
        StringCatalog.Register("infra.package.archiveEncrypted", "安装包已加密，暂不支持解密");
        StringCatalog.Register("infra.package.downloadStalled", "下载停滞（{0} 秒内没有收到数据）");
        StringCatalog.Register("infra.package.downloadTimeout", "下载超时（超过 {0} 分钟）");
        StringCatalog.Register("infra.package.downloadIncomplete", "下载未完成（实到 {0} / 期望 {1} 字节）");
        StringCatalog.Register("infra.package.archiveExtractFailed", "安装包解压失败（{0}）");
        StringCatalog.Register("infra.package.archiveIncomplete", "安装包解压不完整（缺少或大小不符：{0}）");
        StringCatalog.Register("infra.package.archiveUnknownFormat",
            "无法识别的安装包格式（文件头 {0}）；支持 zip、tar.gz、tar.xz、7z 与单文件可执行包");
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

    /// <summary>源未提供 SHA256 且调用方未放行时的拒绝描述。</summary>
    public static string Sha256Missing => StringCatalog.Get("infra.package.sha256Missing");

    /// <summary>本地源文件不存在描述。</summary>
    public static string LocalSourceMissing => StringCatalog.Get("infra.package.localSourceMissing");

    /// <summary>zip-slip 拦截错误模板（{0}=恶意条目名）。</summary>
    public static string ZipSlipError => StringCatalog.Get("infra.package.zipSlip");

    /// <summary>解压边界：条目数上限。</summary>
    public const int MaxArchiveEntries = 200_000;

    /// <summary>解压边界：单个包解压后总字节上限（12 GiB，远高于现有最大发布物）。</summary>
    public const long MaxArchiveBytes = 12L * 1024 * 1024 * 1024;

    /// <summary>条目数超过上限（{0}=上限）。</summary>
    public static string ArchiveTooManyEntries => StringCatalog.Get("infra.package.archiveTooManyEntries");

    /// <summary>解压后总量超过上限（{0}=上限字节）。</summary>
    public static string ArchiveTooLarge => StringCatalog.Get("infra.package.archiveTooLarge");

    /// <summary>加密包不支持。</summary>
    public static string ArchiveEncrypted => StringCatalog.Get("infra.package.archiveEncrypted");

    /// <summary>下载停滞（{0}=秒）。</summary>
    public static string DownloadStalled => StringCatalog.Get("infra.package.downloadStalled");

    /// <summary>下载超时（{0}=分钟）。</summary>
    public static string DownloadTimeout => StringCatalog.Get("infra.package.downloadTimeout");

    /// <summary>下载未完成（{0}=实到字节，{1}=期望字节；重试用尽后的终态）。</summary>
    public static string DownloadIncomplete => StringCatalog.Get("infra.package.downloadIncomplete");

    /// <summary>系统解压器失败（{0}=工具与退出码详情）。</summary>
    public static string ArchiveExtractFailed => StringCatalog.Get("infra.package.archiveExtractFailed");

    /// <summary>系统解压器跑完后复核不通过（{0}=缺失/大小不符的相对路径）。</summary>
    public static string ArchiveIncomplete => StringCatalog.Get("infra.package.archiveIncomplete");

    /// <summary>无法识别的压缩包格式（{0}=文件头十六进制）。</summary>
    public static string ArchiveUnknownFormat => StringCatalog.Get("infra.package.archiveUnknownFormat");
}
