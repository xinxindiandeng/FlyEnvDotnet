using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Utilities;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// PHP 扩展管理视图模型（扩展位 ext:php-ext 数据面，FUNC-04 代表实现）。
/// 定位已装版本实际生效的 php.ini（etc/ 或安装根）→ 解析扩展指令行（extension/zend_extension，含注释禁用行）
/// → 按「扩展名+类型」合并展示为开关条目（任一启用行存在即视为已启用）→ 切换写入内存文本 → 保存落盘。
/// 仅依赖 IPackageStore + 文件 IO；不引用 Avalonia（MVVM 工具包）→ 无显示环境可单测。
/// 边界：保存动作提示「重启 PHP 服务后生效」；不做 php -m 交叉验证（留后续增强）。
/// </summary>
public sealed partial class PhpExtensionViewModel : ObservableObject
{
    // Windows 版 PHP 解压后 ini 在安装根（php.ini），没有 etc/；php-cgi 也读根目录那份。
    private static readonly string[] IniCandidates = ["etc/php.ini", "php.ini", "php.ini-production", "php.ini-development"];

    private readonly IPackageStore _store;
    private readonly ModuleFlag _flag;

    /// <summary>当前编辑中的 ini 全量内容（内存工作副本；保存时落盘）。</summary>
    private string _content = string.Empty;

    /// <summary>当前目标 ini 绝对路径（null=无已装版本或文件缺失）。</summary>
    private string? _iniPath;

    /// <summary>版本切换令牌：丢弃过期加载响应。</summary>
    private int _versionEpoch;

    [ObservableProperty]
    private ObservableCollection<string> _installedVersions = new();

    [ObservableProperty]
    private string? _selectedVersion;

    /// <summary>扩展条目（同名同类型已合并；按名称排序）。</summary>
    [ObservableProperty]
    private ObservableCollection<PhpExtensionItem> _items = new();

    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>ini 位置展示文本（含路径）。</summary>
    [ObservableProperty]
    private string _iniPathLabel = string.Empty;

    /// <summary>是否已定位并读取 php.ini（无 ini 时禁用切换/保存）。</summary>
    [ObservableProperty]
    private bool _hasIni;

    /// <summary>是否忙碌（版本刷新/重载中）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>未保存的变更行数。</summary>
    [ObservableProperty]
    private int _pendingChanges;

    /// <summary>是否可保存（已定位 ini 且有未保存变更）。</summary>
    public bool CanSave => HasIni && PendingChanges > 0;

    partial void OnHasIniChanged(bool value) => OnPropertyChanged(nameof(CanSave));
    partial void OnPendingChangesChanged(int value) => OnPropertyChanged(nameof(CanSave));

    /// <summary>构造 PHP 扩展管理 VM。</summary>
    /// <param name="store">包索引存储（已安装版本/安装根查询）。</param>
    /// <param name="flag">模块标识（php）。</param>
    public PhpExtensionViewModel(IPackageStore store, ModuleFlag flag)
    {
        _store = store;
        _flag = flag;
    }

    /// <summary>刷新已安装版本并加载默认版本的扩展列表（页面激活/重新加载）。</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var entries = await _store.ListAsync(_flag, CancellationToken.None).ConfigureAwait(true);
            var versions = entries
                .Where(x => x.State == PackageState.Installed)
                .Select(x => x.Identity.Version)
                .OrderByDescending(v => v, SemVersionComparer.Instance)
                .ToList();
            InstalledVersions = new ObservableCollection<string>(versions);

            // 保留用户已选（仍安装）否则默认最高版本。
            if (SelectedVersion is null || !versions.Contains(SelectedVersion, StringComparer.OrdinalIgnoreCase))
                SelectedVersion = versions.FirstOrDefault();
            if (versions.Count == 0)
            {
                HasIni = false;
                Items.Clear();
                StatusText = UiStrings.StatusNoInstalled;
                return;
            }
            await LoadIniForVersionAsync(entries, SelectedVersion).ConfigureAwait(true);
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedVersionChanged(string? value)
    {
        // 版本切换 → 异步重载对应 ini（令牌防旧响应覆盖新内容）。
        _ = ReloadForSelectedAsync();
    }

    private async Task ReloadForSelectedAsync()
    {
        if (SelectedVersion is null)
            return;
        var epoch = ++_versionEpoch;
        IsBusy = true;
        try
        {
            var entries = await _store.ListAsync(_flag, CancellationToken.None).ConfigureAwait(true);
            if (epoch != _versionEpoch)
                return;
            await LoadIniForVersionAsync(entries, SelectedVersion).ConfigureAwait(true);
        }
        finally { IsBusy = false; }
    }

    // 按版本定位 php.ini（etc/ → 安装根 → 官方模板）并读取解析；未安装/缺文件 → 空态提示。
    private async Task LoadIniForVersionAsync(IReadOnlyList<PackageIndexEntry> entries, string? version)
    {
        var entry = entries.FirstOrDefault(x =>
            x.State == PackageState.Installed
            && string.Equals(x.Identity.Version, version, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            HasIni = false;
            Items.Clear();
            StatusText = string.Format(UiStrings.PhpExtNoIni, "php.ini");
            return;
        }

        var iniRel = IniCandidates.FirstOrDefault(rel =>
            File.Exists(Path.Combine(entry.ExtractDir, rel.Replace('/', Path.DirectorySeparatorChar))));
        if (iniRel is null)
        {
            HasIni = false;
            Items.Clear();
            _iniPath = null;
            StatusText = string.Format(UiStrings.PhpExtNoIni, "php.ini");
            return;
        }

        var iniPath = Path.Combine(entry.ExtractDir, iniRel.Replace('/', Path.DirectorySeparatorChar));
        _iniPath = iniPath;
        IniPathLabel = string.Format(UiStrings.PhpExtIni, iniPath);

        _content = await File.ReadAllTextAsync(iniPath).ConfigureAwait(true);
        RebuildItems();
        HasIni = true;
        StatusText = UiStrings.StatusReady;
    }

    // 按 (类型,名称) 合并解析行；任一行启用即条目已启用；按名称排序（禁用条目在前）。
    private void RebuildItems()
    {
        var lines = PhpIniEditor.Parse(_content);
        var merged = lines
            .GroupBy(l => (l.Kind, l.Name))
            .Select(g => new PhpExtensionItem
            {
                Name = g.Key.Name,
                Kind = g.Key.Kind,
                Enabled = g.Any(l => l.Enabled),
            })
            .OrderBy(i => i.Enabled)   // false 在前（需启用的更醒目）
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Items = new ObservableCollection<PhpExtensionItem>(merged);
    }

    /// <summary>切换条目启用/禁用（写入内存工作副本；未保存前可反复切换）。</summary>
    [RelayCommand]
    private void Toggle(PhpExtensionItem? item)
    {
        if (item is null || !HasIni || _iniPath is null)
            return;
        var targetEnabled = !item.Enabled;
        // 目标行 = 现状态相反的全部同名同类行（启用→去注释所有禁用行；禁用→注释所有启用行）。
        _content = PhpIniEditor.ApplyEnabled(_content,
            l => l.Kind == item.Kind
                 && string.Equals(l.Name, item.Name, StringComparison.OrdinalIgnoreCase)
                 && l.Enabled != targetEnabled,
            targetEnabled);
        RebuildItems();
        PendingChanges++;
        StatusText = UiStrings.PhpExtHint;
    }

    /// <summary>保存变更到 php.ini（覆盖写回内存工作副本）。</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_iniPath is null || !HasIni || PendingChanges == 0)
            return;
        try
        {
            await File.WriteAllTextAsync(_iniPath, _content).ConfigureAwait(true);
            var saved = PendingChanges;
            PendingChanges = 0;
            StatusText = string.Format(UiStrings.PhpExtSaved, saved);
        }
        catch (Exception ex)
        {
            StatusText = FailureText.FromException(UiStrings.StatusSaveFailed, ex).Text;
        }
    }
}

/// <summary>
/// 扩展开关条目（展示模型）：名称/类型/启用态；StateText 与 ToggleText 随 Enabled 联动。
/// </summary>
public sealed partial class PhpExtensionItem : ObservableObject
{
    /// <summary>扩展名（归一展示名，如 php_curl/opcache）。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>指令类型。</summary>
    public PhpExtensionKind Kind { get; init; }

    /// <summary>是否启用（真=ini 中存在未注释的该扩展行）。</summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>类型展示文本。</summary>
    public string KindText => Kind == PhpExtensionKind.ZendExtension ? UiStrings.PhpExtKindZend : UiStrings.PhpExtKindExtension;

    /// <summary>状态展示文本。</summary>
    public string StateText => Enabled ? UiStrings.PhpExtStateEnabled : UiStrings.PhpExtStateDisabled;

    /// <summary>操作按钮文本。</summary>
    public string ToggleText => Enabled ? UiStrings.PhpExtBtnDisable : UiStrings.PhpExtBtnEnable;

    partial void OnEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ToggleText));
    }
}
