using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 全局日志中心 code-behind：UI 在 GlobalLogView.axaml；本文件仅逻辑
/// （tail 定时刷新节流、空态互斥、过滤变化触发刷新）。
/// </summary>
public partial class GlobalLogView : UserControl, System.IDisposable
{
    private readonly DispatcherTimer _timer = null!;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public GlobalLogView() => InitializeComponent();

    public GlobalLogView(GlobalLogViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // 空态互斥（Lines 集合属性不变，绑定不重估 → CollectionChanged 手动切换）。
        Empty.IsVisible = vm.Lines.Count == 0;
        vm.Lines.CollectionChanged += (_, _) => Empty.IsVisible = vm.Lines.Count == 0;

        RefreshBtn.Click += (_, _) => Refresh(vm);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(GlobalLogViewModel.Keyword)
                or nameof(GlobalLogViewModel.SelectedModule)
                or nameof(GlobalLogViewModel.SelectedLevel))
                Refresh(vm);
        };

        // tail 定时刷新（节流 2s；页面存活期间常驻，Dispose 停止）。
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Refresh(vm);
        _timer.Start();
        Refresh(vm);
    }

    /// <summary>释放定时器（页面切走防泄漏）。</summary>
    public void Dispose() => _timer.Stop();

    // 刷新（节流定时/手动触发；日志尾部数据量小，UI 线程直刷可接受）。
    private static void Refresh(GlobalLogViewModel vm) => Dispatcher.UIThread.Post(vm.Refresh);

    private FlyEnv.Ui.Controls.PlaceholderControl Empty = null!;
    private Avalonia.Controls.Button RefreshBtn = null!;
    private Avalonia.Controls.ListBox List = null!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        Empty = this.FindControl<FlyEnv.Ui.Controls.PlaceholderControl>("Empty")!;
        RefreshBtn = this.FindControl<Avalonia.Controls.Button>("RefreshBtn")!;
        List = this.FindControl<Avalonia.Controls.ListBox>("List")!;
    }
}
