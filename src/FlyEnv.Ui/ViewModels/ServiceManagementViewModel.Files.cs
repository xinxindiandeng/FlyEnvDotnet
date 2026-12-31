using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.TextFiles;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 服务管理视图模型的日志/配置页签：tail 读取、配置加载保存、目录打开与文件定位约定。
/// 启停主链路见 <c>ServiceManagementViewModel.cs</c>。
/// </summary>
public sealed partial class ServiceManagementViewModel
{
    // 配置文件的读取快照（编码/BOM/行尾/时间戳）：保存时必须按它写回，
    // 否则 GBK 配置会被静默改写成 UTF-8（见 LoadConfigAsync 的注释）。
    private ConfigFileSnapshot? _configSnapshot;

    /// <summary>配置语法族（json/ini/xml/yaml/script/log/plain；视图据此选高亮定义）。</summary>
    [ObservableProperty]
    private string _configSyntax = "plain";

    /// <summary>编辑器语言 id（Monaco languageId；由 <see cref="ConfigSyntax"/> 派生）。</summary>
    public string ConfigLanguage => ConfigTextFile.ToLanguageId(ConfigSyntax);

    /// <summary>配置是否有未保存修改（驱动保存按钮与"●"提示）。</summary>
    [ObservableProperty]
    private bool _isConfigDirty;

    /// <summary>配置是否可编辑（未加载/超限/原文件非 UTF-8 时只读，避免把替换字符写回磁盘）。</summary>
    [ObservableProperty]
    private bool _isConfigEditable;


    /// <summary>
    /// 读取日志 tail（模块安装目录 logs/、data/ 优先，回退全局日志目录；验收清单 8）。
    /// 返回文本而非写共享属性：错误日志/访问日志两个页签同时在场，写同一份会被后加载的覆盖。
    /// </summary>
    /// <param name="kind">日志类型（文件名包含匹配；null=全部）。</param>
    public async Task<string> ReadLogsAsync(string? kind)
    {
        try
        {
            var latest = await ResolveLatestLogAsync(kind).ConfigureAwait(true);
            return latest is null ? UiStrings.StatusNoLogs : Tail(latest, 200);
        }
        catch (Exception ex)
        {
            // 读失败别留空白（构造里是 fire-and-forget，异常否则无人观察）。
            // 返回值直接进日志查看器（原始 I/O 面板），正文直出；`ui-raw` 让闸门放行。
            return ex.Message; // ui-raw
        }
    }

    // 模块日志优先：安装目录 logs/（nginx 等）、data/（MySQL 的 flyenv-error.log），再回退全局日志目录。
    // ponytail: 目录启发式，模块多了给档案加 LogLayout 字段升级。
    private async Task<string?> ResolveLatestLogAsync(string? kind)
    {
        var extractDir = await ResolveExtractDirAsync().ConfigureAwait(true);
        var dirs = string.IsNullOrEmpty(extractDir)
            ? new[] { _logsDir }
            : new[] { Path.Combine(extractDir, "logs"), Path.Combine(extractDir, "data"), _logsDir };
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir))
                continue;
            var hit = TryFindLatestLog(dir, kind);
            if (hit is not null)
                return hit;
        }
        return null;
    }

    /// <summary>
    /// 加载配置文件（按安装目录约定定位；未定位到显示占位）。
    ///
    /// <para>为什么不用 <c>File.ReadAllTextAsync</c>：服务配置里 GBK 编码并不罕见
    /// （Windows 上的 nginx.conf/my.ini 常带中文注释）。裸读会按 UTF-8 解出替换字符，
    /// 用户再一点保存就把乱码写回磁盘——配置被永久破坏。这里走
    /// <see cref="ConfigTextFile"/>：保留原编码与行尾、检测丢字符、原子写 + 备份。</para>
    /// </summary>
    [RelayCommand]
    private async Task LoadConfigAsync()
    {
        var extractDir = await ResolveExtractDirAsync().ConfigureAwait(true);
        var path = extractDir is null ? null : TryFindConfigFile(extractDir);
        ConfigPath = path;
        if (path is null)
        {
            _configSnapshot = null;
            IsConfigEditable = false;
            IsConfigDirty = false;
            ConfigSyntax = "plain";
            ConfigText = UiStrings.StatusNoConfig;
            SaveConfigCommand.NotifyCanExecuteChanged();
            return;
        }

        try
        {
            var snapshot = await ConfigTextFile.ReadAsync(path).ConfigureAwait(true);
            _configSnapshot = snapshot;
            ConfigText = snapshot.TooLarge
                ? string.Format(CultureInfo.CurrentCulture, UiStrings.StatusConfigTooLarge,
                    ConfigTextFile.FormatSize(snapshot.ByteLength))
                : snapshot.Text;
            ConfigSyntax = snapshot.Syntax.ToString().ToLowerInvariant();
            IsConfigEditable = snapshot.CanSave;
            IsConfigDirty = false;
            SaveConfigCommand.NotifyCanExecuteChanged();
            // 状态行分三种：过大（ConfigText 已是提示语）、丢字符（不能保存）、正常（显示大小/编码/行尾）。
            StatusText = snapshot.TooLarge
                ? ConfigText
                : snapshot.HadInvalidBytes
                    ? UiStrings.StatusConfigLossy
                    : ConfigTextFile.Describe(snapshot);
        }
        catch (Exception ex)
        {
            // 读失败不清空已展示内容，只在状态行说明（与客户模块页一致）。
            _configSnapshot = null;
            IsConfigEditable = false;
            IsConfigDirty = false;
            SaveConfigCommand.NotifyCanExecuteChanged();
            StatusText = FailureText.FromException(UiStrings.StatusFetchFailed, ex).Text;
        }
    }

    // 语法族变化 → 语言 id 变化（绑定在 CodeEditor.LanguageId 上）。
    partial void OnConfigSyntaxChanged(string value) => OnPropertyChanged(nameof(ConfigLanguage));

    // 编辑配置 → 重算脏标记。只在**脏状态翻转**时通知命令：每键都 NotifyCanExecuteChanged
    // 会让保存按钮每按一个字重绘一次；而"一直脏/一直干净"时按钮状态并没有变。
    partial void OnConfigTextChanged(string value)
    {
        var dirty = ConfigFileSnapshotDirty(value);
        if (dirty == IsConfigDirty)
            return;
        IsConfigDirty = dirty;
        SaveConfigCommand.NotifyCanExecuteChanged();
    }

    private bool ConfigFileSnapshotDirty(string text)
        => _configSnapshot is not null && ConfigTextFile.IsDirty(_configSnapshot, text);

    /// <summary>保存配置文件（写回原路径；未定位到或不可安全写回则只提示）。</summary>
    [RelayCommand(CanExecute = nameof(CanSaveConfigNow))]
    private async Task SaveConfigAsync()
    {
        var snapshot = _configSnapshot;
        if (snapshot is null)
        {
            StatusText = ConfigPath is null ? UiStrings.StatusNoConfig : UiStrings.StatusConfigLossy;
            return;
        }
        if (!snapshot.CanSave)
        {
            // 超限或原文件非 UTF-8：写回会把"已丢字符的文本"固化成磁盘内容。
            StatusText = snapshot.TooLarge ? ConfigText : UiStrings.StatusConfigLossy;
            return;
        }

        try
        {
            _configSnapshot = await ConfigTextFile.WriteAsync(snapshot, ConfigText).ConfigureAwait(true);
            IsConfigDirty = false;
            SaveConfigCommand.NotifyCanExecuteChanged();
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.StatusConfigSaved, snapshot.Path);
        }
        catch (Exception ex)
        {
            StatusText = FailureText.FromException(UiStrings.StatusSaveFailed, ex).Text;
        }
    }

    private bool CanSaveConfigNow() => IsConfigDirty && _configSnapshot?.CanSave == true;

    /// <summary>打开日志所在目录（模块日志优先，回退全局日志目录；系统文件管理器）。</summary>
    [RelayCommand]
    private async Task OpenLogsDirAsync()
    {
        var latest = await ResolveLatestLogAsync(null).ConfigureAwait(true);
        TryOpenDirectory(latest ?? _logsDir);
    }

    /// <summary>打开配置所在目录（定位到配置文件位置；未定位到则提示）。</summary>
    [RelayCommand]
    private void OpenConfigDir()
    {
        if (ConfigPath is null)
        {
            StatusText = UiStrings.StatusNoConfig;
            return;
        }
        var dir = Path.GetDirectoryName(ConfigPath);
        if (string.IsNullOrEmpty(dir))
        {
            StatusText = UiStrings.StatusNoConfig;
            return;
        }
        TryOpenDirectory(dir);
    }

    // LogsDir 下最新修改的 .log 文件（kind 非空则按文件名包含 error/access 过滤；无 → null）。
    internal static string? TryFindLatestLog(string logsDir, string? kind = null)
        => new DirectoryInfo(logsDir)
            .EnumerateFiles("*.log")
            .Where(f => kind is null || f.Name.Contains(kind, System.StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;

    // 配置文件约定定位：{root}/conf/*.conf（nginx/php-fpm）→ {root}/*.ini（php/mysql）→ {root}/*.conf。
    // ponytail: 约定启发式覆盖三大件；档案加 ConfLayout 字段是正解，模块多时升级。
    internal static string? TryFindConfigFile(string extractDir)
    {
        var confDir = Path.Combine(extractDir, "conf");
        if (Directory.Exists(confDir))
        {
            var inConf = Directory.EnumerateFiles(confDir, "*.conf").FirstOrDefault()
                         ?? Directory.EnumerateFiles(confDir, "*.ini").FirstOrDefault();
            if (inConf is not null)
                return inConf;
        }
        return Directory.EnumerateFiles(extractDir, "*.ini").FirstOrDefault()
               ?? Directory.EnumerateFiles(extractDir, "*.conf").FirstOrDefault();
    }

    // 文件末尾 N 行（环形缓冲，大文件也只留 N 行）。
    // 必须共享读写打开：nginx/mysql 会一直握着日志句柄，File.ReadAllLines 默认独占写
    // 直接 IOException("being used by another process")，页面就只剩空白。
    internal static string Tail(string path, int lines)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var ring = new Queue<string>(lines);
        while (reader.ReadLine() is { } line)
        {
            ring.Enqueue(line);
            if (ring.Count > lines)
                ring.Dequeue();
        }
        return string.Join(Environment.NewLine, ring);
    }
}
