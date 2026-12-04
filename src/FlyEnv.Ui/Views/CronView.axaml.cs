using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FlyEnv.Application.Cron;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>定时任务页 code-behind：UI 在 <c>CronView.axaml</c>；本文件只处理预设下拉与 VM 注入。</summary>
public partial class CronView : UserControl
{
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public CronView() => InitializeComponent();

    /// <summary>构造并绑定 VM。</summary>
    /// <param name="vm">定时任务页 VM。</param>
    public CronView(CronViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    // 预设下拉：选中即填入表达式（不覆盖用户已输入的名称/命令）。
    private void OnPresetSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is CronViewModel vm && sender is ComboBox { SelectedItem: CronPreset preset })
            vm.EditSchedule = preset.Expression;
    }
}
