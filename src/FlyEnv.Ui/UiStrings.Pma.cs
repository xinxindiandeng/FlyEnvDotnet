using FlyEnv.Core.Localization;

namespace FlyEnv.Ui;

/// <summary>
/// phpMyAdmin 一键建站扩展页文案（ext:phpmyadmin）。
/// 与其它 partial 文件同样从 Lang/*.json 取值（key 缺失回退 zh-CN，见 StringCatalog）。
/// </summary>
internal static partial class UiStrings
{
    /// <summary>页签标题（模块页页签与页面标识同名，短）。</summary>
    public static string PmaTitle => StringCatalog.Get("ui.pma.title");

    /// <summary>页头说明。</summary>
    public static string PmaHeader => StringCatalog.Get("ui.pma.header");

    /// <summary>phpMyAdmin 版本标签。</summary>
    public static string PmaVersion => StringCatalog.Get("ui.pma.version");

    /// <summary>PHP 版本标签。</summary>
    public static string PmaPhpVersion => StringCatalog.Get("ui.pma.phpVersion");

    /// <summary>域名标签。</summary>
    public static string PmaDomain => StringCatalog.Get("ui.pma.domain");

    /// <summary>端口标签。</summary>
    public static string PmaPort => StringCatalog.Get("ui.pma.port");

    /// <summary>跳过 hosts 写入复选框。</summary>
    public static string PmaSkipHosts => StringCatalog.Get("ui.pma.skipHosts");

    /// <summary>跳过 hosts 的后果说明。</summary>
    public static string PmaSkipHostsHint => StringCatalog.Get("ui.pma.skipHostsHint");

    /// <summary>安装最新版按钮。</summary>
    public static string PmaBtnInstall => StringCatalog.Get("ui.pma.btnInstall");

    /// <summary>创建站点按钮。</summary>
    public static string PmaBtnCreate => StringCatalog.Get("ui.pma.btnCreate");

    /// <summary>根目录展示（{0}=路径）。</summary>
    public static string PmaRoot => StringCatalog.Get("ui.pma.root");

    /// <summary>未安装 phpMyAdmin 提示。</summary>
    public static string PmaNoInstalled => StringCatalog.Get("ui.pma.noInstalled");

    /// <summary>未安装 PHP 提示。</summary>
    public static string PmaNoPhp => StringCatalog.Get("ui.pma.noPhp");

    /// <summary>安装中。</summary>
    public static string PmaInstalling => StringCatalog.Get("ui.pma.installing");

    /// <summary>安装完成（{0}=版本）。</summary>
    public static string PmaInstalled => StringCatalog.Get("ui.pma.installed");

    /// <summary>安装失败（{0}=原因）。</summary>
    public static string PmaInstallFailed => StringCatalog.Get("ui.pma.installFailed");

    /// <summary>在线源无可用版本。</summary>
    public static string PmaNoVersions => StringCatalog.Get("ui.pma.noVersions");

    /// <summary>站点已创建（{0}=域名，{1}=端口）。</summary>
    public static string PmaCreated => StringCatalog.Get("ui.pma.created");

    /// <summary>创建失败（{0}=原因）。</summary>
    public static string PmaCreateFailed => StringCatalog.Get("ui.pma.createFailed");

    /// <summary>站点已存在的提示（{0}=域名）。</summary>
    public static string PmaExists => StringCatalog.Get("ui.pma.exists");

    /// <summary>底部说明（它不是常驻服务）。</summary>
    public static string PmaHint => StringCatalog.Get("ui.pma.hint");
}
