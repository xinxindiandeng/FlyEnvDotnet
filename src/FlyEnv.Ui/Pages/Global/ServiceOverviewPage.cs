using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>服务总览页组件（global:service-overview；跨模块服务一览 + 一键启停）。</summary>
public sealed class ServiceOverviewPage : PageComponentBase
{
    private readonly ServiceOverviewView _view;

    public ServiceOverviewPage(ServiceOverviewViewModel vm)
    {
        _view = new ServiceOverviewView(vm);
    }

    public override string Id => "global:service-overview";
    public override string Title => UiStrings.OverviewTitle;
    public override string Icon => "🗂";
    public override Control View => _view;

    /// <summary>切入：刷新已安装/运行态（ViewModel 自动刷新 + 常驻订阅实时同步）。</summary>
    public override void OnActivated() { }

    /// <summary>切出/销毁：释放常驻订阅。</summary>
    public override void Dispose() => _view.Dispose();
}
