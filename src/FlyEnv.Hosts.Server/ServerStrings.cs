using FlyEnv.Core.Localization;

namespace FlyEnv.Hosts.Server;

/// <summary>
/// 服务器宿主文案字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 当前仅承载无头服务器占位横幅；后续入口文案统一于此。
/// </summary>
internal static class ServerStrings
{
    static ServerStrings()
    {
        StringCatalog.Register("hosts.server.placeholderBanner", "flyenv-server: P0 骨架（无头服务器宿主未实现）");
    }

    /// <summary>无头服务器占位横幅。</summary>
    public static string PlaceholderBanner => StringCatalog.Get("hosts.server.placeholderBanner");
}
