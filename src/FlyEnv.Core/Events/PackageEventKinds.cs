namespace FlyEnv.Core.Events;

/// <summary>
/// 包生命周期事件种类字典（PackageEvent.Kind 取值集中维护，避免魔数散落）。
/// PackageManager 发布、UI/CLI 订阅均引用本常量；新增种类在此扩展并保持单一事实源（P7）。
/// </summary>
public static class PackageEventKinds
{
    /// <summary>单源查询失败（降级广播，不中断整体查询）。</summary>
    public const string FetchError = "fetch-error";

    /// <summary>开始下载（状态机 Downloading）。</summary>
    public const string Downloading = "downloading";

    /// <summary>下载校验通过（状态机 Downloaded）。</summary>
    public const string Downloaded = "downloaded";

    /// <summary>安装完成（状态机 Installed）。</summary>
    public const string Installed = "installed";

    /// <summary>卸载完成（版本目录已删除、索引登记已移除）。</summary>
    public const string Uninstalled = "uninstalled";

    /// <summary>安装失败（状态机 Failed）。</summary>
    public const string Failed = "failed";

    /// <summary>滚动替换完成（A10：新实例就绪、旧实例已排空）。</summary>
    public const string Replaced = "replaced";

    /// <summary>核心替换完成（A8 L4：新核心已就位、重启待定）。</summary>
    public const string CoreReplaced = "core-replaced";

    /// <summary>回滚完成（A8 / P5 步骤 4：从回滚点切回旧版本）。</summary>
    public const string RolledBack = "rolled-back";
}
