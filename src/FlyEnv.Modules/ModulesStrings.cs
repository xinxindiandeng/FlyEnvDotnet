using FlyEnv.Core.Localization;

namespace FlyEnv.Modules;

/// <summary>
/// 模块层文案字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 承载 IInstallableModule 安装流程的流式进度消息；新增语言仅需追加 Register。
/// </summary>
internal static class ModulesStrings
{
    static ModulesStrings()
    {
        StringCatalog.Register("modules.install.versionNotFound", "未找到可安装版本：{0}");
        StringCatalog.Register("modules.install.start", "开始安装 {0} {1}");
        StringCatalog.Register("modules.install.failed", "安装失败：{0}");
        StringCatalog.Register("modules.install.done", "安装完成：{0}");
    }

    /// <summary>未找到可安装版本（{0}=版本号）。</summary>
    public static string VersionNotFound => StringCatalog.Get("modules.install.versionNotFound");

    /// <summary>开始安装（{0}=模块名，{1}=版本）。</summary>
    public static string Start => StringCatalog.Get("modules.install.start");

    /// <summary>安装失败（{0}=原因）。</summary>
    public static string Failed => StringCatalog.Get("modules.install.failed");

    /// <summary>安装完成（{0}=解压目录）。</summary>
    public static string Done => StringCatalog.Get("modules.install.done");
}
