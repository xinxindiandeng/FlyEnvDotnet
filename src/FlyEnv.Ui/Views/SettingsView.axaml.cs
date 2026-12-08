using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using FlyEnv.Application.Events;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 全局设置页 code-behind：UI 在 SettingsView.axaml（标签语言），本文件仅逻辑
/// （依赖注入、条件页签追加、另存为对话框、主题名转换）。
/// </summary>
public partial class SettingsView : UserControl, IDisposable
{
    /// <summary>构造设置页。</summary>
    /// <param name="vm">设置视图模型。</param>
    /// <param name="startupGroups">启动组 VM（null=隐藏「启动组」页签）。</param>
    /// <param name="diagnostics">诊断中心 VM（null=隐藏页签）。</param>
    /// <param name="audit">审计查询 VM（null=隐藏页签）。</param>
    /// <param name="logCenter">全局日志中心 VM（null=隐藏页签）。</param>
    /// <param name="events">事件总线（诊断页订阅）。</param>
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public SettingsView() => InitializeComponent();

    public SettingsView(
        SettingsViewModel vm,
        StartupGroupViewModel? startupGroups = null,
        DiagnosticsViewModel? diagnostics = null,
        AuditQueryViewModel? audit = null,
        GlobalLogViewModel? logCenter = null,
        IEventBus? events = null)
    {
        InitializeComponent();
        DataContext = vm;

        // 另存为：保存对话框（StorageProvider）→ VM 写指定路径。
        SaveAsBtn.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this);
            var file = top?.StorageProvider is { } sp
                ? await sp.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = UiStrings.SettingsBtnSaveAs,
                    SuggestedFileName = "config.json",
                    DefaultExtension = "json",
                    FileTypeChoices = new[]
                    {
                        new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } },
                    },
                }).ConfigureAwait(true)
                : null;
            if (file is not null)
                await vm.SaveConfigAsAsync(file.Path.LocalPath).ConfigureAwait(true);
        };

        // 条件页签（VM 未注入则隐藏）。
        if (startupGroups is not null)
            Tabs.Items.Add(new TabItem { Header = UiStrings.SiteGroupTitle, Content = new StartupGroupView(startupGroups) });
        if (diagnostics is not null && events is not null)
            Tabs.Items.Add(new TabItem { Header = UiStrings.TabDiagnostics, Content = new DiagnosticsView(diagnostics, events) });
        if (audit is not null)
            Tabs.Items.Add(new TabItem { Header = UiStrings.TabAudit, Content = new AuditQueryView(audit) });
        if (logCenter is not null)
            Tabs.Items.Add(new TabItem { Header = UiStrings.MenuLogCenter, Content = new GlobalLogView(logCenter) });
    }

    /// <summary>释放内嵌页签视图（诊断/日志中心各自带定时器与事件订阅，不释放会继续驱动共享 VM）。</summary>
    public void Dispose()
    {
        foreach (var tab in Tabs.Items.OfType<TabItem>())
            if (tab.Content is IDisposable disposable)
                disposable.Dispose();
    }

    private Avalonia.Controls.Button SaveAsBtn = null!;
    private Avalonia.Controls.TabControl Tabs = null!;

    // 手写 InitializeComponent（运行时加载对应 .axaml + x:Name 字段赋值）。
    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        SaveAsBtn = this.FindControl<Avalonia.Controls.Button>("SaveAsBtn")!;
        Tabs = this.FindControl<Avalonia.Controls.TabControl>("Tabs")!;
    }
}
