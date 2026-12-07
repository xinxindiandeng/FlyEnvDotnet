using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Execution;
using FlyEnv.Application.Terminal;
using FlyEnv.Application.TextFiles;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>路径下拉项（Name 空则显示路径全名）。</summary>
public sealed record CustomerPathOption(string Name, string Path)
{
    /// <summary>下拉显示文本。</summary>
    public string Display => string.IsNullOrWhiteSpace(Name) ? Path : Name;

    /// <summary>由路径条目构造。</summary>
    /// <param name="entry">路径条目。</param>
    /// <returns>下拉项。</returns>
    public static CustomerPathOption From(CustomerPathEntry entry) => new(entry.Name, entry.Path);
}

/// <summary>
/// 自定义模块页 VM（对齐 demo CustomerModule/Index.vue 的三页签：执行项 / 配置 / 日志）。
/// 定义来自 <c>customer-modules.json</c>；本 VM 不做启停编排，交由
/// <see cref="CustomerModuleRuntime"/>（组合根注入，null=只读）。
/// </summary>
public sealed partial class CustomerModuleViewModel : ObservableObject, IDisposable
{
    private readonly CustomerModuleDefinition _module;
    private readonly CustomerModuleRuntime? _runtime;
    private readonly TerminalSessionFactory? _terminal;
    // 以管理员重启后退出当前实例：退出涉及 UI 生命周期与未保存编辑，属组合根职责，
    // 故以回调注入（默认 null = 只拉起新实例，不自动退出）。
    private readonly Action? _exitAfterRestart;
    // 时钟（默认系统时间）：状态行的 HH:mm:ss 由它取。可注入是为了截图/单测能拿到
    // 稳定输出——否则同一页面两次渲染的像素永远不同，视觉回归基线无从建立。
    private readonly Func<DateTime> _clock;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    // 配置编辑快照（编码/BOM/行尾/时间戳）：保存时按它还原字节布局，脏判定也以它为准。
    private ConfigFileSnapshot? _configSnapshot;

    // 大文件预警阈值：超过就提示"编辑可能卡顿"。512 KB 是实测手感的分界——
    // 再大 TextBox 的文本布局会明显掉帧，而配置文件正常都在几十 KB 量级。
    private const long ConfigLargeWarnBytes = 512 * 1024;

    // 自动加载开关：构造期置 false（不在 ctor 里发起 IO，避免单测出现后台竞态），
    // 由页面切入时的 RefreshStates 打开——此后切换下拉即自动载入对应文件。
    private bool _autoLoadEnabled;

    // 配置加载的最后请求号：只有最新请求允许落结果。切换下拉是"即发即忘"，
    // 旧文件的慢读可能在用户已切到新文件之后才完成；没有这道闸，界面会被旧内容覆盖
    // （Linux CI 上表现为偶发"切了页签文本还是上一个文件"）。
    private int _configLoadVersion;

    // 最近一次配置加载任务（测试等待自动加载落定用；不要用固定延时轮询）。
    private Task _pendingConfigLoad = Task.CompletedTask;

    /// <summary>最近一次配置加载任务（含自动加载；等待它落定即可，无需轮询）。</summary>
    public Task ConfigLoadCompleted => _pendingConfigLoad;

    /// <summary>构造自定义模块 VM。</summary>
    /// <param name="module">模块定义。</param>
    /// <param name="runtime">运行时（null=只读）。</param>
    /// <param name="terminal">终端会话工厂（null=不提供「终端」交互执行）。</param>
    /// <param name="clock">时钟（null=系统本地时间）；状态行时间戳取自它。</param>
    public CustomerModuleViewModel(
        CustomerModuleDefinition module,
        CustomerModuleRuntime? runtime,
        TerminalSessionFactory? terminal = null,
        Func<DateTime>? clock = null,
        Action? exitAfterRestart = null)
    {
        _module = module;
        _runtime = runtime;
        _terminal = terminal;
        _exitAfterRestart = exitAfterRestart;
        _clock = clock ?? (static () => DateTime.Now);
        foreach (var item in module.Items)
            Items.Add(new CustomerExecItemViewModel(module, item, runtime, Append));
        foreach (var entry in module.ConfigPaths)
            ConfigPaths.Add(CustomerPathOption.From(entry));
        foreach (var entry in module.LogPaths)
            LogPaths.Add(CustomerPathOption.From(entry));

        SelectedConfig = ConfigPaths.Count > 0 ? ConfigPaths[0] : null;
        SelectedLog = LogPaths.Count > 0 ? LogPaths[0] : null;
        _status = module.Items.Count == 0
            ? UiStrings.CustomerEmpty
            : string.Format(CultureInfo.CurrentCulture, "{0}: {1}", module.Label, module.Items.Count);
    }

    /// <summary>页面标题（模块显示名）。</summary>
    public string Title => _module.Label;

    /// <summary>模块标识（副标题）。</summary>
    public string Subtitle => _module.Id;

    /// <summary>执行项。</summary>
    public ObservableCollection<CustomerExecItemViewModel> Items { get; } = new();

    /// <summary>配置文件下拉项。</summary>
    public ObservableCollection<CustomerPathOption> ConfigPaths { get; } = new();

    /// <summary>日志文件下拉项。</summary>
    public ObservableCollection<CustomerPathOption> LogPaths { get; } = new();

    /// <summary>是否有执行项。</summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>
    /// 是否显示「以管理员身份重启」入口：存在 isSudo 执行项，且当前是可提权但未提权的状态。
    /// 已是管理员（无需重启）或平台不支持（重启也无用）时不显示，避免给出无效按钮。
    /// </summary>
    public bool CanRestartElevated
        => _runtime is not null
           && _runtime.ElevationStatus == ElevationStatus.NotElevated
           && Items.Any(item => item.IsSudo);

    /// <summary>以管理员身份重启应用（拉起新实例后由组合根退出当前实例）。</summary>
    [RelayCommand]
    private void RestartElevated()
    {
        if (!CanRestartElevated || _runtime is null)
            return;
        if (_runtime.TryRestartElevated())
            _exitAfterRestart?.Invoke();
    }

    /// <summary>
    /// 用户点了「终端」：由视图层负责开窗（VM 不碰窗口），参数是已装配好的终端 VM。
    /// </summary>
    public event EventHandler<TerminalViewModel>? TerminalRequested;

    /// <summary>是否配置了配置文件。</summary>
    public bool HasConfig => ConfigPaths.Count > 0;

    /// <summary>是否配置了日志文件。</summary>
    public bool HasLogs => LogPaths.Count > 0;

    /// <summary>选中的配置文件（切换即自动加载）。</summary>
    [ObservableProperty]
    private CustomerPathOption? _selectedConfig;

    /// <summary>选中的日志文件。</summary>
    [ObservableProperty]
    private CustomerPathOption? _selectedLog;

    /// <summary>配置内容（可编辑；行尾统一为 \n，保存时按原行尾还原）。</summary>
    [ObservableProperty]
    private string _configText = string.Empty;

    /// <summary>日志内容（尾部若干行，只读）。</summary>
    [ObservableProperty]
    private string _logText = string.Empty;

    /// <summary>执行输出汇总区。</summary>
    [ObservableProperty]
    private string _execOutput = string.Empty;

    /// <summary>状态行。</summary>
    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>配置元信息摘要（"1.2 KB · utf-8 · CRLF · Json"）。</summary>
    [ObservableProperty]
    private string _configInfo = string.Empty;

    /// <summary>配置警告（超大 / 非 UTF-8 / 外部已修改；空=无）。</summary>
    [ObservableProperty]
    private string _configWarning = string.Empty;

    /// <summary>配置是否有未保存修改。</summary>
    [ObservableProperty]
    private bool _isConfigDirty;

    /// <summary>配置是否可编辑（未加载或超限时不可编辑）。</summary>
    [ObservableProperty]
    private bool _isConfigEditable;

    /// <summary>当前配置语法族（供视图选高亮定义：json/ini/xml/yaml/script/log/plain）。</summary>
    [ObservableProperty]
    private string _configSyntax = "plain";

    /// <summary>编辑器语言 id（Monaco languageId；由 <see cref="ConfigSyntax"/> 派生）。</summary>
    public string ConfigLanguage => ConfigTextFile.ToLanguageId(ConfigSyntax);

    /// <summary>刷新全部执行项运行态并载入首个配置文件（切入页面时调用）。</summary>
    public void RefreshStates()
    {
        foreach (var item in Items)
            item.RefreshState();

        _autoLoadEnabled = true;
        if (HasConfig)
            _ = LoadConfigAsync();
    }

    // 切换配置文件 → 自动加载（对齐 demo：下拉即换文件，无需再点「加载」）。
    partial void OnSelectedConfigChanged(CustomerPathOption? value)
    {
        if (value is not null && _autoLoadEnabled && !_disposed)
            _ = LoadConfigAsync();
    }

    // 语法族变化 → 语言 id 变化（绑定在 CodeEditor.LanguageId 上）。
    partial void OnConfigSyntaxChanged(string value) => OnPropertyChanged(nameof(ConfigLanguage));

    // 编辑配置 → 重算脏标记（保存按钮可用性与"未保存"提示都依赖它）。
    // 只在**脏状态翻转**时通知命令：NotifyCanExecuteChanged 会让绑定的按钮重新评估可用性，
    // 每键都触发等于每按一个字重绘一次工具栏；而"一直脏"或"一直干净"时按钮状态并没变。
    partial void OnConfigTextChanged(string value)
    {
        var dirty = ConfigFileSnapshotDirty(value);
        if (dirty == IsConfigDirty)
            return;
        IsConfigDirty = dirty;
        SaveConfigCommand.NotifyCanExecuteChanged();
    }

    // 加载配置文件：成功即建立编辑快照；失败只在状态行提示，不清空已展示内容。
    // 并发语义：后发起的加载胜出——旧请求的慢读结果直接丢弃（见 _configLoadVersion）。
    [RelayCommand]
    private Task LoadConfigAsync()
    {
        _pendingConfigLoad = LoadConfigCoreAsync();
        return _pendingConfigLoad;
    }

    private async Task LoadConfigCoreAsync()
    {
        var version = Interlocked.Increment(ref _configLoadVersion);
        var target = SelectedConfig;
        if (target is null)
        {
            Status = UiStrings.CustomerNoPath;
            return;
        }

        try
        {
            var snapshot = await ConfigTextFile.ReadAsync(target.Path, _cts.Token).ConfigureAwait(true);
            if (version != Volatile.Read(ref _configLoadVersion))
                return; // 已有更新的加载请求（用户切走了），旧结果不得覆盖新文本。

            _configSnapshot = snapshot;
            ConfigSyntax = snapshot.Syntax.ToString().ToLowerInvariant();
            ConfigInfo = ConfigTextFile.Describe(snapshot);
            IsConfigEditable = snapshot.CanSave;
            ConfigWarning = BuildConfigWarning(snapshot);
            ConfigText = snapshot.Text;
            IsConfigDirty = false;
            SaveConfigCommand.NotifyCanExecuteChanged();
            Status = target.Path;
        }
        catch (OperationCanceledException)
        {
            // 页面已释放：忽略。
        }
        catch (Exception ex)
        {
            if (version != Volatile.Read(ref _configLoadVersion))
                return; // 旧请求的失败也不该覆盖当前文件的状态行。

            _configSnapshot = null;
            IsConfigEditable = false;
            ConfigWarning = string.Empty;
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerLoadFailed, ex.Message);
            // 快照没了 → 保存命令的可用性判据变了，必须显式通知：
            // 之前这里漏了，只是碰巧被"每次按键都通知"掩盖（见 OnConfigTextChanged 的注释）。
            SaveConfigCommand.NotifyCanExecuteChanged();
        }
    }

    // 保存配置：原子写 + 一次性备份；写成功才更新快照与脏标记（磁盘是事实源）。
    [RelayCommand(CanExecute = nameof(CanSaveConfigNow))]
    private async Task SaveConfigAsync()
    {
        var snapshot = _configSnapshot;
        if (snapshot is null)
        {
            Status = UiStrings.CustomerNoPath;
            return;
        }

        try
        {
            // 外部改动提示：只提示不阻断——用户明确按了保存，以编辑器内容为准。
            var onDisk = File.Exists(snapshot.Path) ? File.GetLastWriteTimeUtc(snapshot.Path) : snapshot.LastWriteUtc;
            var changedOutside = onDisk != snapshot.LastWriteUtc;

            var saved = await ConfigTextFile.WriteAsync(snapshot, ConfigText, _cts.Token).ConfigureAwait(true);
            _configSnapshot = saved;
            ConfigInfo = ConfigTextFile.Describe(saved);
            IsConfigDirty = false;
            SaveConfigCommand.NotifyCanExecuteChanged();
            Status = changedOutside
                ? string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerConfigSavedOverwritten, saved.Path)
                : string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerConfigSaved, _clock().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        }
        catch (OperationCanceledException)
        {
            // 页面已释放：忽略。
        }
        catch (Exception ex)
        {
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerSaveFailed, ex.Message);
        }
    }

    private bool CanSaveConfigNow() => IsConfigDirty && _configSnapshot?.CanSave == true;

    // 还原到上次加载/保存的内容（丢弃未保存修改）。
    [RelayCommand]
    private void RevertConfig()
    {
        if (_configSnapshot is null)
            return;
        ConfigText = _configSnapshot.Text;
        IsConfigDirty = false;
        SaveConfigCommand.NotifyCanExecuteChanged();
        Status = UiStrings.CustomerConfigReverted;
    }

    /// <summary>是否提供终端（组合根注入了会话工厂）。</summary>
    public bool HasTerminal => _terminal is not null;

    // 打开交互式终端：把执行项的命令行交给内嵌终端（进程不退出、可继续输入）。
    [RelayCommand]
    private void OpenTerminal(CustomerExecItemViewModel? item)
    {
        if (item is null)
            return;

        if (_terminal is null)
        {
            Status = UiStrings.CustomerNoPath;
            return;
        }

        var command = item.CommandText;
        if (string.IsNullOrWhiteSpace(command))
        {
            Status = UiStrings.CustomerEmpty;
            return;
        }

        TerminalRequested?.Invoke(this, new TerminalViewModel(
            _terminal,
            string.Format(CultureInfo.CurrentCulture, "{0} · {1}", Title, item.Name),
            command));
    }

    // 加载日志尾部（复用既有 Tail：只读末 200 行，避免大文件全量读）。
    [RelayCommand]
    private Task LoadLogAsync()
    {
        var target = SelectedLog;
        if (target is null)
        {
            Status = UiStrings.CustomerNoPath;
            return Task.CompletedTask;
        }
        try
        {
            LogText = File.Exists(target.Path)
                ? ServiceManagementViewModel.Tail(target.Path, 200)
                : string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerLoadFailed, target.Path);
            Status = target.Path;
        }
        catch (Exception ex)
        {
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerLoadFailed, ex.Message);
        }
        return Task.CompletedTask;
    }

    // 执行项输出回调：追加到输出区（新内容在前，避免长输出把最新挤到看不见）。
    private void Append(string text)
    {
        ExecOutput = ExecOutput.Length == 0 ? text : text + Environment.NewLine + ExecOutput;
        Status = _clock().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>释放（取消在途 IO）。</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { /* 已释放 */ }
        _cts.Dispose();
    }

    // 脏判定：无快照=不脏；否则忽略行尾差异比较文本。
    private bool ConfigFileSnapshotDirty(string text) => _configSnapshot is not null && ConfigTextFile.IsDirty(_configSnapshot, text);

    // 不可编辑原因：超限 / 非 UTF-8 各给一条明确提示（都在读取阶段就确定，不会等到保存才失败）。
    // 另加一档「可编辑但会卡」的预警：4 MiB 上限以内的文件仍会全量灌进 TextBox，
    // 而 TextBox 的文本布局是 O(n)——几 MB 时输入会明显掉帧。提前告知比让用户等更诚实。
    internal static string BuildConfigWarning(ConfigFileSnapshot snapshot)
    {
        if (snapshot.TooLarge)
            return string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerConfigTooLarge, ConfigTextFile.FormatSize(snapshot.ByteLength));
        if (snapshot.HadInvalidBytes)
            return UiStrings.CustomerConfigLossy;
        if (snapshot.ByteLength > ConfigLargeWarnBytes)
            return string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerConfigLarge, ConfigTextFile.FormatSize(snapshot.ByteLength));
        return string.Empty;
    }
}
