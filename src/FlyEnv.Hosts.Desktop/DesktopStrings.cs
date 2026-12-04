using FlyEnv.Core.Localization;

namespace FlyEnv.Hosts.Desktop;

/// <summary>
/// 桌面宿主文案字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 承载进程入口与控制台输出文案；新增语言仅需在目录追加 Register。
/// </summary>
internal static class DesktopStrings
{
    static DesktopStrings()
    {
        StringCatalog.Register("hosts.desktop.singleInstanceConflict", "[flyenv] 已有实例在运行（单实例锁冲突），退出。");
        StringCatalog.Register("hosts.desktop.startFailed", "[flyenv] 启动失败：{0}");
        StringCatalog.Register("hosts.desktop.moduleHostSpawnFailed", "ModuleHost 拉起失败：{0}");
    }

    /// <summary>单实例锁冲突提示。</summary>
    public static string SingleInstanceConflict => StringCatalog.Get("hosts.desktop.singleInstanceConflict");

    /// <summary>启动失败（{0}=异常消息）。</summary>
    public static string StartFailed => StringCatalog.Get("hosts.desktop.startFailed");

    /// <summary>ModuleHost 拉起失败（{0}=错误消息）。</summary>
    public static string ModuleHostSpawnFailed => StringCatalog.Get("hosts.desktop.moduleHostSpawnFailed");
}
