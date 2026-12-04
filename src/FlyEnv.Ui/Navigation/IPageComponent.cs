using Avalonia.Controls;

namespace FlyEnv.Ui.Navigation;

/// <summary>
/// 页面组件契约（窗口容器化重构：组件层）。
/// 所有页面（全局页/模块页/扩展位）实现本接口，由 <see cref="PageRegistry"/> 注册、
/// <see cref="NavigationService"/> 按 Id 切换挂载。
/// 生命周期：切入 OnActivated（加载数据/订阅）→ 切出 OnDeactivated（释放订阅）→ IDisposable 释放资源。
/// </summary>
public interface IPageComponent : IDisposable
{
    /// <summary>唯一标识（"global:settings" / "module:nginx"）。</summary>
    string Id { get; }

    /// <summary>标题（菜单/页签展示）。</summary>
    string Title { get; }

    /// <summary>图标（侧边栏菜单）。</summary>
    string Icon { get; }

    /// <summary>页面控件（惰性创建；首次 Navigate 时经 Factory 构建）。</summary>
    Control View { get; }

    /// <summary>切入：加载数据/订阅事件（默认空）。</summary>
    void OnActivated();

    /// <summary>切出：释放订阅（默认空；IDisposable 兜底资源释放）。</summary>
    void OnDeactivated();
}
