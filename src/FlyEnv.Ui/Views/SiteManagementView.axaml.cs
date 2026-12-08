using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>站点管理页签 code-behind：仅注入 ViewModel（UI 在 SiteManagementView.axaml）。</summary>
public partial class SiteManagementView : UserControl
{
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public SiteManagementView() => InitializeComponent();

    public SiteManagementView(SiteManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        // 页面激活即读已装 PHP 版本（后台 IO，不阻塞 UI 线程）。
        vm.RefreshPhpVersionsCommand.Execute(null);

        // 配置编辑器在列表下方：点「配置」时用户视口还停在列表，不滚过去就看不到任何反馈。
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SiteManagementViewModel.IsShowingConfig) || !vm.IsShowingConfig)
                return;
            // IsVisible 刚置 true 时布局还没算，等一轮排版再滚到编辑器。
            Dispatcher.UIThread.Post(ConfigEditor.BringIntoView, DispatcherPriority.Loaded);
        };
    }

    private Border ConfigEditor = null!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        ConfigEditor = this.FindControl<Border>("ConfigEditor")!;
    }
}
