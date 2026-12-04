using FlyEnv.Core.Localization;

namespace FlyEnv.Hosts.ModuleHost;

/// <summary>
/// ModuleHost 宿主文案字典（i18n 就绪：key → zh-CN 默认值，经 Core StringCatalog）。
/// 承载进程入口、握手异常与占位执行错误文案。
/// </summary>
internal static class ModuleHostStrings
{
    static ModuleHostStrings()
    {
        StringCatalog.Register("hosts.modulehost.startFailed", "[flyenv-mh] 启动失败：{0}");
        StringCatalog.Register("hosts.modulehost.handshakeClosed", "握手失败：Desktop 关闭连接");
        StringCatalog.Register("hosts.modulehost.handshakeRejected", "握手被拒绝：令牌无效或版本不兼容");
        StringCatalog.Register("hosts.modulehost.execNotSupported", "P0 骨架不支持服务执行（A3 留待 P3）");
    }

    /// <summary>启动失败（{0}=异常消息）。</summary>
    public static string StartFailed => StringCatalog.Get("hosts.modulehost.startFailed");

    /// <summary>握手失败：Desktop 关闭连接。</summary>
    public static string HandshakeClosed => StringCatalog.Get("hosts.modulehost.handshakeClosed");

    /// <summary>握手被拒绝：令牌无效或版本不兼容。</summary>
    public static string HandshakeRejected => StringCatalog.Get("hosts.modulehost.handshakeRejected");

    /// <summary>骨架不支持服务执行（P3 才生效）。</summary>
    public static string ExecNotSupported => StringCatalog.Get("hosts.modulehost.execNotSupported");
}
