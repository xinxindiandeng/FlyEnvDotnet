using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 启动组视图模型（P8 设置扩充 / demo StartupGroup 简版）。
/// 勾选生命周期模块 → 保存为启动组（startup-groups.json）→ 一键启动组。
/// VM 无 Avalonia 依赖，可单测。
/// </summary>
public sealed partial class StartupGroupViewModel : ObservableObject
{
    /// <summary>模块选择行（勾选加入启动组）。</summary>
    public sealed partial class ModuleChoice : ObservableObject
    {
        /// <summary>模块标识。</summary>
        public string Flag { get; }

        /// <summary>显示名。</summary>
        public string DisplayName { get; }

        /// <summary>模块图标标记（与侧边栏/总览同一套派生规则）。</summary>
        public string Monogram { get; }

        /// <summary>模块分类（卡片副标题）。</summary>
        public ModuleCategory Category { get; }

        /// <summary>是否加入启动组（勾选）。</summary>
        [ObservableProperty]
        private bool _selected;

        /// <summary>构造选择行。</summary>
        public ModuleChoice(string flag, string displayName, string? monogram = null,
            ModuleCategory category = ModuleCategory.Console)
        {
            Flag = flag;
            DisplayName = displayName;
            Monogram = monogram ?? ModuleUiMeta.Monogram(displayName);
            Category = category;
        }
    }

    private readonly ModuleRuntimeStore _runtime;
    private readonly Func<string, CancellationToken, Task<string>> _readFile;
    private readonly Func<string, string, CancellationToken, Task> _writeFile;
    private readonly string _path;

    /// <summary>可加入启动组的模块（生命周期模块全集）。</summary>
    public ObservableCollection<ModuleChoice> Modules { get; } = new();

    /// <summary>当前勾选数量（页头胶囊实时显示）。</summary>
    public int SelectedCount => Modules.Count(m => m.Selected);

    /// <summary>状态文本。</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>构造启动组 VM。</summary>
    /// <param name="runtime">模块运行态门面（组合根统一注入；启动组逐个启动）。</param>
    /// <param name="registry">模块注册表（生命周期模块列表）。</param>
    /// <param name="path">持久化文件路径（startup-groups.json）。</param>
    /// <param name="readFile">读文件委托。</param>
    /// <param name="writeFile">写文件委托。</param>
    public StartupGroupViewModel(
        ModuleRuntimeStore runtime, IModuleRegistry registry, string path,
        Func<string, CancellationToken, Task<string>> readFile,
        Func<string, string, CancellationToken, Task> writeFile)
    {
        _runtime = runtime;
        _path = path;
        _readFile = readFile;
        _writeFile = writeFile;
        foreach (var flag in registry.LifecycleFlags())
        {
            // 显示名经 ModuleUiMeta（descriptor 元数据优先；平台无关显示）。
            var descriptor = registry.Resolve(flag);
            var name = descriptor is null ? flag.Name : ModuleUiMeta.DisplayName(descriptor);
            var choice = new ModuleChoice(
                flag.Name, name,
                descriptor is null ? null : ModuleUiMeta.Monogram(descriptor),
                descriptor?.Category ?? ModuleCategory.Console);
            choice.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ModuleChoice.Selected))
                    OnPropertyChanged(nameof(SelectedCount));
            };
            Modules.Add(choice);
        }
        // 初始载入 fire-and-forget（缺失/损坏静默回退空勾选）。
        // 暴露可等待任务供测试消除轮询抖动——与 SettingsViewModel.LoadCompleted 同款做法：
        // 否则「构造后立刻断言勾选状态」是在和异步载入赛跑，会随机红。
        LoadCompleted = LoadAsync(CancellationToken.None);
    }

    /// <summary>初始载入任务（测试用它替代任意 Task.Delay）。</summary>
    public Task LoadCompleted { get; }

    /// <summary>一键启动组（勾选模块逐个启动；未安装跳过；失败聚结提示）。</summary>
    [RelayCommand]
    private async Task StartGroupAsync()
    {
        var failures = 0;
        foreach (var choice in Modules.Where(m => m.Selected))
        {
            var flag = new ModuleFlag(choice.Flag);
            var version = await _runtime.LatestInstalledVersionAsync(flag).ConfigureAwait(true);
            if (version is null)
                continue; // 未安装：跳过（启动组语义=尽量启动已装模块）。
            if (!(await _runtime.StartAsync(flag, version).ConfigureAwait(true)).Succeeded)
                failures++;
        }
        StatusText = failures == 0
            ? UiStrings.SiteGroupStarted
            : string.Format(CultureInfo.CurrentCulture, UiStrings.ModuleOpsFailed, failures);
    }

    /// <summary>保存当前勾选为启动组（JSON 持久化）。</summary>
    [RelayCommand]
    private async Task SaveGroupAsync()
    {
        try
        {
            var flags = Modules.Where(m => m.Selected).Select(m => m.Flag).ToArray();
            var json = JsonSerializer.Serialize(new { group = flags }, new JsonSerializerOptions { WriteIndented = true });
            await _writeFile(_path, json, CancellationToken.None).ConfigureAwait(true);
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SiteGroupSaved, flags.Length);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SiteGroupSaveFailed, ex.Message);
        }
    }

    /// <summary>载入已保存启动组（勾选回填；缺失/损坏忽略）。</summary>
    private async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            var text = await _readFile(_path, ct).ConfigureAwait(true);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("group", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var saved = new HashSet<string>(arr.EnumerateArray().Select(x => x.GetString()).Where(s => s is not null)!);
                foreach (var choice in Modules)
                    choice.Selected = saved.Contains(choice.Flag);
            }
        }
        catch (Exception)
        {
            // 缺失/损坏 → 空勾选（fail-closed）。
        }
    }
}
