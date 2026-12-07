using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// 包管理页 code-behind：UI 在 PackageManagementView.axaml；本文件仅逻辑
/// （本地包导入对话框、空态 Hint、FUNC-09 集合订阅单点管理）。
/// </summary>
public partial class PackageManagementView : UserControl
{
    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public PackageManagementView() => InitializeComponent();

    public PackageManagementView(PackageManagerViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // 空态 Hint（本地包目录动态注入）。
        Empty.Hint = string.Format(System.Globalization.CultureInfo.CurrentCulture, UiStrings.PkgNoVersionsHint, vm.DownloadsDir);

        // FUNC-09：Versions 集合实例替换时先退订旧集合再挂新订阅（避免重复订阅泄漏）。
        System.Collections.Specialized.INotifyCollectionChanged? subscribed = null;
        void OnCollectionChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
            => Empty.IsVisible = vm.Versions.Count == 0;
        void UpdateEmpty()
        {
            Empty.IsVisible = vm.Versions.Count == 0;
            if (!ReferenceEquals(subscribed, vm.Versions))
            {
                if (subscribed is not null)
                    subscribed.CollectionChanged -= OnCollectionChanged;
                subscribed = vm.Versions;
                subscribed.CollectionChanged += OnCollectionChanged;
            }
        }
        UpdateEmpty();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PackageManagerViewModel.Versions))
                UpdateEmpty();
        };

        // 本地包导入（选 zip → 复制到 downloads → 本地源列出）。
        ImportBtn.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this);
            var files = top?.StorageProvider is { } sp
                ? await sp.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = UiStrings.PkgBtnImport,
                    AllowMultiple = false,
                    FileTypeFilter = new[] { new FilePickerFileType(UiStrings.PkgImportFilter) { Patterns = new[] { "*.zip" } } },
                }).ConfigureAwait(true)
                : null;
            if (files is { Count: > 0 })
                await vm.ImportLocalPackageCommand.ExecuteAsync(files[0].Path.LocalPath).ConfigureAwait(true);
        };
    }

    private Avalonia.Controls.Button ImportBtn = null!;
    private FlyEnv.Ui.Controls.PlaceholderControl Empty = null!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        ImportBtn = this.FindControl<Avalonia.Controls.Button>("ImportBtn")!;
        Empty = this.FindControl<FlyEnv.Ui.Controls.PlaceholderControl>("Empty")!;
    }
}
