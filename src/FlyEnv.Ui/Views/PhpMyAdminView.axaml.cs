using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// phpMyAdmin 一键建站视图（扩展位 ext:phpmyadmin）。
/// 仅 UI 装配（XAML）+ 逻辑入口（VM 驱动刷新/安装/建站），保持前后分离。
/// </summary>
public partial class PhpMyAdminView : UserControl
{
    public PhpMyAdminView() => InitializeComponent();

    public PhpMyAdminView(PhpMyAdminViewModel vm)
        : this()
    {
        DataContext = vm;
        // 页面激活即读已装清单（IO 后台，不阻塞 UI 线程）。
        vm.RefreshCommand.Execute(null);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
