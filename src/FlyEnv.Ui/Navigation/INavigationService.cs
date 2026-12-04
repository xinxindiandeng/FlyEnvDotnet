namespace FlyEnv.Ui.Navigation;

/// <summary>导航服务（导航层：唯一调度入口）。</summary>
public interface INavigationService
{
    /// <summary>当前激活组件（null=占位/未导航）。</summary>
    IPageComponent? Current { get; }

    /// <summary>当前组件变化事件（Shell 可订阅刷新菜单选中态）。</summary>
    event Action<IPageComponent?>? CurrentChanged;

    /// <summary>按 Id 导航（缓存命中复用实例 → 未命中 Factory 创建 → 上一页失活不销毁 → 挂载 → OnActivated；失败降级占位）。</summary>
    void Navigate(string id);
}
