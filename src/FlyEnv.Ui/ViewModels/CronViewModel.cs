using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Cron;

namespace FlyEnv.Ui.ViewModels;

/// <summary>定时任务行（展示投影；启用开关直接落到服务）。</summary>
public sealed partial class CronTaskRowVm : ObservableObject
{
    private readonly CronService _service;

    /// <summary>构造行。</summary>
    /// <param name="model">任务模型。</param>
    /// <param name="service">服务（启用开关回写）。</param>
    public CronTaskRowVm(CronTask model, CronService service)
    {
        Model = model;
        _service = service;
    }

    /// <summary>底层任务。</summary>
    public CronTask Model { get; }

    /// <summary>名称。</summary>
    public string Name => Model.Name;

    /// <summary>cron 表达式。</summary>
    public string Schedule => Model.Schedule;

    /// <summary>命令行（单行展示，过长由界面省略）。</summary>
    public string Command => Model.Command.Replace('\n', ' ');

    /// <summary>是否启用（勾选即落盘；停用时清空下次执行）。</summary>
    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled == value)
                return;
            _service.SetEnabled(Model.Id, value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(NextRunText));
        }
    }

    /// <summary>下次执行文本。</summary>
    public string NextRunText => Model.Enabled
        ? Model.NextRunAt is { } next
            ? next.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.CurrentCulture)
            : "—"
        : UiStrings.CronDisabled;

    /// <summary>上次执行文本。</summary>
    public string LastRunText => Model.LastRunAt is { } last
        ? last.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.CurrentCulture)
        : UiStrings.CronNever;

    /// <summary>上次结果文本。</summary>
    public string LastResultText => Model.LastExitCode switch
    {
        null => "—",
        0 => UiStrings.CronSuccess,
        var code => string.Format(CultureInfo.CurrentCulture, UiStrings.CronExitCode, code),
    };

    /// <summary>上次是否失败（决定文字颜色）。</summary>
    public bool LastFailed => Model.LastExitCode is not (null or 0) || !string.IsNullOrEmpty(Model.LastError);

    /// <summary>累计执行次数文本。</summary>
    public string RunCountText => Model.RunCount.ToString(CultureInfo.CurrentCulture);

    /// <summary>最近错误（空=无）。</summary>
    public string LastErrorText => Model.LastError ?? string.Empty;

    /// <summary>是否有错误（界面显示提示行）。</summary>
    public bool HasError => !string.IsNullOrEmpty(Model.LastError);

    /// <summary>模型变更后刷新全部派生属性。</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Schedule));
        OnPropertyChanged(nameof(Command));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(NextRunText));
        OnPropertyChanged(nameof(LastRunText));
        OnPropertyChanged(nameof(LastResultText));
        OnPropertyChanged(nameof(LastFailed));
        OnPropertyChanged(nameof(RunCountText));
        OnPropertyChanged(nameof(LastErrorText));
        OnPropertyChanged(nameof(HasError));
    }
}

/// <summary>
/// 定时任务页 VM（对齐 demo Cron 的核心面：任务列表 + 增删改 + 立即执行 + 输出查看）。
/// demo 的「系统计划任务」列表（读 Windows 计划任务/launchd）未迁移；本页只管自管任务。
/// VM 无 Avalonia 依赖，可单测（服务注入，时钟可注入）。
/// </summary>
public sealed partial class CronViewModel : ObservableObject, IDisposable
{
    private readonly CronService _service;
    private readonly string _storePath;

    // UI 调度器（组合根注入 Dispatcher.UIThread.Post；单测/无头为 null）。
    // 刻意不在构造时缓存 SynchronizationContext：VM 由组合根在 Avalonia 生命周期启动前构造，
    // 那时 Current 为 null，会把"后台线程直接改 UI 状态"误当成默认路径。
    private readonly Action<Action>? _post;

    private string? _editingId;
    private bool _disposed;

    /// <summary>任务列表。</summary>
    public ObservableCollection<CronTaskRowVm> Tasks { get; } = [];

    /// <summary>常用表达式预设。</summary>
    public IReadOnlyList<CronPreset> Presets => CronExpression.Presets;

    /// <summary>当前选中任务（选中即加载输出）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginEditCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunNowCommand))]
    private CronTaskRowVm? _selected;

    /// <summary>编辑区是否展开。</summary>
    [ObservableProperty]
    private bool _isEditing;

    /// <summary>编辑：名称。</summary>
    [ObservableProperty]
    private string _editName = string.Empty;

    /// <summary>编辑：命令行。</summary>
    [ObservableProperty]
    private string _editCommand = string.Empty;

    /// <summary>编辑：cron 表达式。</summary>
    [ObservableProperty]
    private string _editSchedule = "*/5 * * * *";

    /// <summary>编辑：是否启用。</summary>
    [ObservableProperty]
    private bool _editEnabled = true;

    /// <summary>状态行（保存/执行/校验提示）。</summary>
    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>选中任务的输出日志。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutput))]
    private string _output = string.Empty;

    /// <summary>是否有输出（空态占位用）。</summary>
    public bool HasOutput => Output.Length > 0;

    /// <summary>持久化文件路径（界面提示用）。</summary>
    public string StorePath => _storePath;

    /// <summary>构造定时任务页 VM。</summary>
    /// <param name="service">定时任务服务。</param>
    /// <param name="storePath">任务文件路径（仅用于界面提示）。</param>
    /// <param name="post">UI 线程调度（组合根传 <c>Dispatcher.UIThread.Post</c>；null=无 UI，不自动刷新）。</param>
    public CronViewModel(CronService service, string storePath, Action<Action>? post = null)
    {
        _service = service;
        _storePath = storePath;
        _post = post;
        _service.TaskCompleted += OnTaskCompleted;
        Reload();
        if (!string.IsNullOrEmpty(_service.Error))
            Status = _service.Error;
    }

    // 调度器执行完成（线程池线程）→ 切回 UI 线程刷新行。
    // 执行链里有 ConfigureAwait(false)，事件一定不在 UI 线程上；没有调度器时**不做任何刷新**，
    // 否则就是跨线程改 ObservableCollection / 属性绑定（Avalonia 会抛 invalid-thread 或静默损坏）。
    private void OnTaskCompleted(object? sender, string taskId) => _post?.Invoke(RefreshRows);

    /// <summary>重建任务列表（保留选中项）。</summary>
    public void Reload()
    {
        var selectedId = Selected?.Model.Id;
        Tasks.Clear();
        foreach (var task in _service.Tasks)
            Tasks.Add(new CronTaskRowVm(task, _service));

        Selected = Tasks.FirstOrDefault(r => r.Model.Id == selectedId) ?? Tasks.FirstOrDefault();
        OnPropertyChanged(nameof(HasTasks));
    }

    /// <summary>是否有任务（空态占位用）。</summary>
    public bool HasTasks => Tasks.Count > 0;

    // 原地刷新（不重建集合，避免界面闪动）。
    private void RefreshRows()
    {
        foreach (var row in Tasks)
            row.Refresh();
        if (Selected is not null)
            Output = _service.ReadOutput(Selected.Model.Id);
    }

    partial void OnSelectedChanged(CronTaskRowVm? value)
    {
        Output = value is null ? string.Empty : _service.ReadOutput(value.Model.Id);
    }

    /// <summary>展开编辑区：新建。</summary>
    [RelayCommand]
    private void New()
    {
        _editingId = null;
        EditName = string.Empty;
        EditCommand = string.Empty;
        EditSchedule = "*/5 * * * *";
        EditEnabled = true;
        IsEditing = true;
        Status = string.Empty;
    }

    /// <summary>展开编辑区：编辑选中任务。</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void BeginEdit()
    {
        if (Selected is null)
            return;
        _editingId = Selected.Model.Id;
        EditName = Selected.Model.Name;
        EditCommand = Selected.Model.Command;
        EditSchedule = Selected.Model.Schedule;
        EditEnabled = Selected.Model.Enabled;
        IsEditing = true;
        Status = string.Empty;
    }

    private bool HasSelection() => Selected is not null;

    /// <summary>保存（校验表达式与命令；成功后重建列表并选中该任务）。</summary>
    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(EditCommand))
        {
            Status = UiStrings.CronEmptyCommand;
            return;
        }
        if (!CronExpression.TryParse(EditSchedule, out var expression, out var error))
        {
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CronInvalidSchedule, error);
            return;
        }

        try
        {
            if (_editingId is null)
            {
                var created = _service.Add(EditName, EditCommand, expression!.Text, EditEnabled);
                _editingId = created.Id;
            }
            else
            {
                _service.Update(_editingId, EditName, EditCommand, expression!.Text, EditEnabled);
            }

            IsEditing = false;
            Status = UiStrings.CronSaved;
            var id = _editingId;
            _editingId = null;
            Reload();
            Selected = Tasks.FirstOrDefault(r => r.Model.Id == id) ?? Selected;
        }
        catch (ArgumentException ex)
        {
            // 表达式非法：状态栏给「保存成功/失败」通用语 + 异常类型，正文进日志（FailureText）。
            // 表达式非法：状态栏给本地化前缀 + 异常类型，正文进日志（FailureText）。
            Status = FailureText.FromException(UiStrings.CronInvalidSchedule, ex).Text;
        }
    }

    /// <summary>取消编辑。</summary>
    [RelayCommand]
    private void Cancel()
    {
        IsEditing = false;
        _editingId = null;
        Status = string.Empty;
    }

    /// <summary>删除选中任务（二次确认在界面完成）。</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Delete()
    {
        if (Selected is null)
            return;
        var name = Selected.Model.Name;
        _service.Remove(Selected.Model.Id);
        Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CronDeleted, name);
        Reload();
    }

    /// <summary>立即执行选中任务（等待完成并刷新输出）。</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task RunNowAsync()
    {
        if (Selected is null)
            return;

        var id = Selected.Model.Id;
        Status = UiStrings.CronRunning;
        var result = await _service.RunNowAsync(id, CancellationToken.None).ConfigureAwait(true);
        Status = result.Executed
            ? string.Format(CultureInfo.CurrentCulture, UiStrings.CronRunDone, result.ExitCode)
            : result.Error ?? UiStrings.CronRunSkipped;
        RefreshRows();
    }

    /// <summary>刷新列表与输出（界面定时器/手动刷新共用）。</summary>
    [RelayCommand]
    private void Refresh()
    {
        RefreshRows();
        if (Selected is not null)
            Output = _service.ReadOutput(Selected.Model.Id);
    }

    /// <summary>清空选中任务的输出日志文件。</summary>
    [RelayCommand]
    private void ClearOutput()
    {
        if (Selected is null)
            return;
        Output = string.Empty;
        Status = _service.ClearOutput(Selected.Model.Id)
            ? UiStrings.CronOutputCleared
            : UiStrings.CronOutputClearFailed;
    }

    /// <summary>释放（取消事件订阅）。</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _service.TaskCompleted -= OnTaskCompleted;
    }
}
