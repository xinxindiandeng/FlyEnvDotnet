using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 设置视图模型（P8 界面 08）：通用设置（主题/关闭即托盘）+ 全局配置读写。
/// 通用设置持久化到 settings.json；全局配置（config.json）支持打开/保存/载入默认。
/// 损坏回退默认不阻塞（fail-closed）；VM 无 Avalonia 依赖，可单测。
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    // 设置键名直接取 Infrastructure 的常量：字符串在两处各写一遍，改一处忘另一处就会
    // 「设置页保存了、路径解析读不到」（这类漂移本项目已经踩过：同一逻辑两份拷贝迟早翻车）。
    private const string PathDownloadsKey = FlyEnv.Infrastructure.Platform.PathConfiguration.DownloadsSettingsKey;

    private readonly string _settingsPath;
    private readonly string _configPath;
    private readonly Func<string, CancellationToken, Task<string>> _readFile;
    private readonly Func<string, string, CancellationToken, Task> _writeFile;

    /// <summary>主题模式。</summary>
    [ObservableProperty]
    private ThemeMode _themeMode = ThemeMode.System;

    /// <summary>关闭窗口时缩小到托盘（true=常驻管理语义；false=直接退出）。</summary>
    [ObservableProperty]
    private bool _closeToTray = true;

    /// <summary>启动后隐藏主界面、仅保留托盘图标（对应 demo Setup/AutoHide；下次启动生效）。</summary>
    [ObservableProperty]
    private bool _autoHide;

    /// <summary>启动应用时自动启动上次运行的服务（false=默认不自动启动）。</summary>
    [ObservableProperty]
    private bool _startServicesOnLaunch;

    /// <summary>开机自启（登录时运行 FlyEnv；由宿主在启动时应用到系统）。</summary>
    [ObservableProperty]
    private bool _launchOnStartup;

    /// <summary>启动时自动检查软件更新（对应 demo AutoUpdate autoCheck；后端检查能力接入后生效）。</summary>
    [ObservableProperty]
    private bool _autoCheckUpdates;

    /// <summary>界面语言（保存后重启生效；默认第一项 zh-CN）。</summary>
    [ObservableProperty]
    private LanguageOption _language = LanguagePacks.Supported[0];

    /// <summary>网络代理开关（对应 demo ProxySet：下载/请求走代理）。</summary>
    [ObservableProperty]
    private bool _proxyEnabled;

    /// <summary>代理服务器地址（host:port；如 127.0.0.1:8090）。</summary>
    [ObservableProperty]
    private string _proxyServer = string.Empty;

    /// <summary>界面字体族（空=系统默认；重启生效，经 FontManagerOptions 应用）。</summary>
    [ObservableProperty]
    private string _uiFont = string.Empty;

    /// <summary>代码字体族（空=内置等宽；日志/配置/审计文本框跟随，保存后即时生效）。</summary>
    [ObservableProperty]
    private string _codeFont = string.Empty;

    /// <summary>代码字号（默认 12；保存后即时生效）。</summary>
    [ObservableProperty]
    private int _codeFontSize = (int)CodeFontManager.DefaultFontSize;

    /// <summary>
    /// 模块显隐项（对应 demo ModuleShowHide：绑定 ModuleItem.IsSidebarVisible，
    /// 侧栏行控件订阅同步；null=未注入模块列表，设置页不显示显隐区块）。
    /// </summary>
    public IReadOnlyList<ModuleItem>? ModuleVisibilityItems { get; }

    /// <summary>语言选项（下拉绑定）。</summary>
    public IReadOnlyList<LanguageOption> LanguageChoices => LanguagePacks.Supported;

    /// <summary>日志目录（只读展示；R3 paths.logs）。</summary>
    public string LogsDir { get; }

    /// <summary>
    /// 当前**生效**的下载目录（只读展示；<see cref="DownloadsDir"/> 里的设置要重启才生效，
    /// 两者可能不同，所以必须分开显示——不然用户会以为改完就已经搬走了）。
    /// </summary>
    public string DownloadsDirCurrent { get; }

    /// <summary>下载目录设置（空=默认 &lt;运行目录&gt;/downloads；保存后需重启生效）。</summary>
    [ObservableProperty]
    private string _downloadsDir = string.Empty;

    /// <summary>「当前生效：…」整句（XAML 里不拼字符串，格式化只在 VM 一处）。</summary>
    public string DownloadsDirCurrentLabel => DownloadsDirCurrent.Length == 0
        ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, UiStrings.SettingsDownloadsDirCurrent, DownloadsDirCurrent);

    /// <summary>全局配置文件路径。</summary>
    public string ConfigPath => _configPath;

    /// <summary>全局配置内容（JSON 文本，可编辑）。</summary>
    [ObservableProperty]
    private string _configText = string.Empty;

    /// <summary>状态文本（保存/载入结果）。</summary>
    [ObservableProperty]
    private string _statusText = UiStrings.StatusReady;

    /// <summary>主题选项（下拉绑定）。</summary>
    public IReadOnlyList<ThemeMode> ThemeChoices { get; } = new[] { ThemeMode.Light, ThemeMode.Dark, ThemeMode.System };

    /// <summary>代码字号选项（下拉绑定；覆盖常见等宽阅读字号）。</summary>
    public IReadOnlyList<int> CodeFontSizeChoices { get; } = new[] { 11, 12, 13, 14, 16, 18 };

    /// <summary>
    /// 构造设置视图模型。
    /// </summary>
    /// <param name="logsDir">日志目录。</param>
    /// <param name="settingsPath">通用设置文件路径（settings.json）。</param>
    /// <param name="configPath">全局配置文件路径（config.json）。</param>
    /// <param name="readFile">读文件委托（返回文本；缺失返回 "{}"）。</param>
    /// <param name="writeFile">写文件委托。</param>
    /// <param name="load">初始载入持久化设置（默认执行）。</param>
    /// <param name="downloadsDirPath">当前生效的下载目录（只读展示；空=不显示该行）。</param>
    public SettingsViewModel(
        string logsDir, string settingsPath, string configPath,
        Func<string, CancellationToken, Task<string>> readFile,
        Func<string, string, CancellationToken, Task> writeFile,
        IReadOnlyList<ModuleItem>? moduleItems = null,
        bool load = true,
        string downloadsDirPath = "")
    {
        LogsDir = logsDir;
        _settingsPath = settingsPath;
        _configPath = configPath;
        _readFile = readFile;
        _writeFile = writeFile;
        ModuleVisibilityItems = moduleItems;
        DownloadsDirCurrent = downloadsDirPath;
        if (load)
        {
            // 初始载入 fire-and-forget（失败静默回退默认）；暴露可等待任务供测试消除轮询抖动。
            _loadTask = LoadPersistedAsync(CancellationToken.None);
        }
    }

    /// <summary>初始载入任务（load=false 时为 null；测试用它替代任意 Task.Delay）。</summary>
    public Task? LoadCompleted => _loadTask;

    private Task? _loadTask;

    /// <summary>主题变更 → 即时应用（UI 线程调用）。</summary>
    partial void OnThemeModeChanged(ThemeMode value) => ThemeManager.Apply(value);

    /// <summary>代码字体变更 → 即时应用（无 Application 时跳过，单测安全）。</summary>
    partial void OnCodeFontChanged(string value) => CodeFontManager.Apply(value, CodeFontSize);

    /// <summary>代码字号变更 → 即时应用。</summary>
    partial void OnCodeFontSizeChanged(int value) => CodeFontManager.Apply(CodeFont, value);

    /// <summary>保存通用设置（主题/关闭即托盘 → settings.json）。</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            var settings = new Dictionary<string, string>
            {
                ["theme"] = ThemeMode.ToString(),
                ["closeToTray"] = CloseToTray ? "true" : "false",
                ["autoHide"] = AutoHide ? "true" : "false",
                ["language"] = Language.Code,
                ["startServicesOnLaunch"] = StartServicesOnLaunch ? "true" : "false",
                ["launchOnStartup"] = LaunchOnStartup ? "true" : "false",
                ["autoCheckUpdates"] = AutoCheckUpdates ? "true" : "false",
                ["proxyEnabled"] = ProxyEnabled ? "true" : "false",
                ["proxyServer"] = ProxyServer,
                // 下载目录：空 = 用默认（运行目录下的 downloads）。
                ["downloadsDir"] = DownloadsDir.Trim(),
                ["uiFont"] = UiFont,
                ["codeFont"] = CodeFont,
                ["codeFontSize"] = CodeFontSize.ToString(CultureInfo.InvariantCulture),
                // 隐藏模块 = 显隐开关为 false 的 flag（逗号分隔；与平面 string 结构一致）。
                ["hiddenModules"] = ModuleVisibilityItems is null
                    ? string.Empty
                    : string.Join(",", ModuleVisibilityItems
                        .Where(i => !i.IsSidebarVisible)
                        .Select(i => i.Flag.Name)),
            };
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            await _writeFile(_settingsPath, json, CancellationToken.None).ConfigureAwait(true);
            // 下载目录在启动时解析（PathConfiguration 构造一次），所以改完必须重启才生效——
            // 这时候只说"已保存"就是在骗人，得把"要重启"说出来。
            var pendingDownloads = !string.Equals(DownloadsDir.Trim(), DownloadsDirCurrent.Trim(), StringComparison.OrdinalIgnoreCase);
            StatusText = pendingDownloads ? UiStrings.SettingsSavedRestart : UiStrings.SettingsSaved;
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SettingsInvalidConfig, ex.Message);
        }
    }

    // 启动时载入持久化设置（主题/关闭即托盘；缺失/损坏回退默认不阻塞）。
    private async Task LoadPersistedAsync(CancellationToken ct)
    {
        try
        {
            var text = await _readFile(_settingsPath, ct).ConfigureAwait(true);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("theme", out var theme)
                && Enum.TryParse<ThemeMode>(theme.GetString(), out var mode))
            {
                ThemeMode = mode;
            }
            if (doc.RootElement.TryGetProperty("closeToTray", out var tray)
                && bool.TryParse(tray.GetString(), out var closeToTray))
            {
                CloseToTray = closeToTray;
            }
            if (doc.RootElement.TryGetProperty("autoHide", out var autoHideValue)
                && bool.TryParse(autoHideValue.GetString(), out var autoHide))
            {
                AutoHide = autoHide;
            }
            if (doc.RootElement.TryGetProperty("startServicesOnLaunch", out var autoStart)
                && bool.TryParse(autoStart.GetString(), out var startServices))
            {
                StartServicesOnLaunch = startServices;
            }
            if (doc.RootElement.TryGetProperty("launchOnStartup", out var launch)
                && bool.TryParse(launch.GetString(), out var launchOnStartup))
            {
                LaunchOnStartup = launchOnStartup;
            }
            if (doc.RootElement.TryGetProperty("autoCheckUpdates", out var autoCheck)
                && bool.TryParse(autoCheck.GetString(), out var autoCheckUpdates))
            {
                AutoCheckUpdates = autoCheckUpdates;
            }
            if (doc.RootElement.TryGetProperty("language", out var language)
                && language.GetString() is { Length: > 0 } code
                && LanguagePacks.Supported.FirstOrDefault(o => string.Equals(o.Code, code, StringComparison.OrdinalIgnoreCase)) is { } option)
            {
                Language = option;
            }
            if (doc.RootElement.TryGetProperty("proxyEnabled", out var proxyOn)
                && bool.TryParse(proxyOn.GetString(), out var proxyEnabled))
            {
                ProxyEnabled = proxyEnabled;
            }
            if (doc.RootElement.TryGetProperty("proxyServer", out var proxySrv))
            {
                ProxyServer = proxySrv.GetString() ?? string.Empty;
            }
            if (ReadString(doc.RootElement, PathDownloadsKey) is { } downloadsDir)
            {
                DownloadsDir = downloadsDir;
            }
            if (doc.RootElement.TryGetProperty("uiFont", out var font))
            {
                UiFont = font.GetString() ?? string.Empty;
            }
            if (ReadString(doc.RootElement, "codeFont") is { } codeFont)
            {
                CodeFont = codeFont;
            }
            if (ReadString(doc.RootElement, "codeFontSize") is { } codeSizeText
                && int.TryParse(codeSizeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var codeSize)
                && codeSize > 0)
            {
                CodeFontSize = codeSize;
            }
            if (doc.RootElement.TryGetProperty("hiddenModules", out var hidden)
                && ModuleVisibilityItems is not null)
            {
                var hiddenFlags = (hidden.GetString() ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var item in ModuleVisibilityItems)
                    item.IsSidebarVisible = !hiddenFlags.Contains(item.Flag.Name);
            }
        }
        catch (Exception)
        {
            // 缺失/损坏 → 保持默认（fail-closed）。
        }
    }

    // 读取字符串型设置值（缺失/非字符串 → null；单键类型损坏不拖垮整包载入）。
    private static string? ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
