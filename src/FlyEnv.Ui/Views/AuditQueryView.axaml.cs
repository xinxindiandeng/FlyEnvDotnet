using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>审计查询页 code-behind：UI 在 AuditQueryView.axaml；本文件仅首次自动查询。</summary>
public partial class AuditQueryView : UserControl
{
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public AuditQueryView() => InitializeComponent();

    public AuditQueryView(AuditQueryViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        vm.QueryCommand.Execute(null); // 首次进入自动查询（免手动点）。
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
