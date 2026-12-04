using Avalonia.Controls;
using FlyEnv.Ui.Navigation;

namespace FlyEnv.Ui.Pages;

/// <summary>
/// 页面组件基类（组件层）：标准实现 Id/Title/Icon/View + 空生命周期。
/// 具体页面继承并注入依赖（组合根经 Factory 闭包捕获）。
/// </summary>
public abstract class PageComponentBase : IPageComponent
{
    /// <inheritdoc />
    public abstract string Id { get; }

    /// <inheritdoc />
    public abstract string Title { get; }

    /// <inheritdoc />
    public virtual string Icon => "";

    /// <inheritdoc />
    public abstract Control View { get; }

    /// <inheritdoc />
    public virtual void OnActivated() { }

    /// <inheritdoc />
    public virtual void OnDeactivated() { }

    /// <inheritdoc />
    public virtual void Dispose() { }
}
