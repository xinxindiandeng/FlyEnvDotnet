using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Execution;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Ui.Navigation;
using FlyEnv.Ui.Pages.Modules;

namespace FlyEnv.Ui.ViewModels;

/// <summary>自定义模块列表行（管理页左栏）。</summary>
public sealed record CustomerModuleRow(string Id, string Label, int ItemCount)
{
    /// <summary>列表显示文本（显示名 · 标识 · 执行项数）。</summary>
    public string Display => string.Format(
        CultureInfo.CurrentCulture, "{0} · {1} ({2})", Label, Id, ItemCount);
}

/// <summary>
/// 执行项编辑行（管理页右栏；<see cref="ToDefinition"/> 转领域定义）。
/// 命令来源用 <see cref="IsFileCommand"/> 二态表示：false=命令字符串，true=脚本文件。
/// </summary>
public sealed partial class CustomerItemEditorViewModel : ObservableObject
{
    /// <summary>执行项标识（kebab-case）。</summary>
    [ObservableProperty]
    private string _id = string.Empty;

    /// <summary>显示名。</summary>
    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>说明。</summary>
    [ObservableProperty]
    private string _comment = string.Empty;

    /// <summary>命令字符串（<see cref="IsFileCommand"/> = false 时使用）。</summary>
    [ObservableProperty]
    private string _command = string.Empty;

    /// <summary>脚本文件路径（<see cref="IsFileCommand"/> = true 时使用）。</summary>
    [ObservableProperty]
    private string _commandFile = string.Empty;

    /// <summary>是否脚本文件来源。</summary>
    [ObservableProperty]
    private bool _isFileCommand;

    /// <summary>是否注册为受管服务（长驻，可启停）。</summary>
    [ObservableProperty]
    private bool _isService;

    /// <summary>是否需要管理员权限（仅提示，不代输密码）。</summary>
    [ObservableProperty]
    private bool _isSudo;

    /// <summary>PID 落盘路径（空=不下盘）。</summary>
    [ObservableProperty]
    private string _pidPath = string.Empty;

    /// <summary>该执行项的配置文件（每行「名称|路径」，名称可省）。</summary>
    [ObservableProperty]
    private string _configPaths = string.Empty;

    /// <summary>该执行项的日志文件（每行「名称|路径」，名称可省）。</summary>
    [ObservableProperty]
    private string _logPaths = string.Empty;

    /// <summary>移除本行的请求（由管理页 VM 注入：行内按钮直接移除自己，无需 XAML 找父级）。</summary>
    public Action<CustomerItemEditorViewModel>? RemoveRequested { get; set; }

    /// <summary>移除本行。</summary>
    [RelayCommand]
    private void Remove() => RemoveRequested?.Invoke(this);

    /// <summary>转领域定义（不做校验，校验在保存时统一做）。</summary>
    /// <returns>执行项定义。</returns>
    public CustomerModuleExecItemDefinition ToDefinition()
    {
        var configPaths = CustomerPathText.Parse(ConfigPaths);
        var logPaths = CustomerPathText.Parse(LogPaths);
        return new CustomerModuleExecItemDefinition
        {
            Id = Id,
            Name = Name,
            Comment = Comment,
            CommandType = IsFileCommand ? CustomerCommandType.File : CustomerCommandType.Command,
            Command = IsFileCommand ? string.Empty : Command,
            CommandFile = IsFileCommand ? CommandFile : string.Empty,
            IsService = IsService,
            IsSudo = IsSudo,
            PidPath = PidPath,
            ConfigPaths = configPaths,
            LogPaths = logPaths,
        };
    }

    /// <summary>由领域定义装载编辑行。</summary>
    /// <param name="item">执行项定义。</param>
    /// <returns>编辑行。</returns>
    public static CustomerItemEditorViewModel From(CustomerModuleExecItemDefinition item) => new()
    {
        Id = item.Id,
        Name = item.Name,
        Comment = item.Comment,
        IsFileCommand = item.CommandType == CustomerCommandType.File,
        Command = item.Command,
        CommandFile = item.CommandFile,
        IsService = item.IsService,
        IsSudo = item.IsSudo,
        PidPath = item.PidPath,
        // 执行项级路径也必须带过来：否则"编辑后保存"会静默清空手写在 JSON 里的路径。
        ConfigPaths = CustomerPathText.Format(item.ConfigPaths),
        LogPaths = CustomerPathText.Format(item.LogPaths),
    };
}

/// <summary>
/// 自定义模块管理页 VM（全局页）：图形化增删改 <c>customer-modules.json</c> 并**即时生效**。
/// 保存链路：规范化 → 校验 → 落盘（原子写）→ 注册表注销/注册 → 页面注册表同步 → 侧栏重建。
/// 决策：先落盘再生效——磁盘是跨会话的事实源，运行时只是它的投影；落盘失败则不动运行时。
/// </summary>
public sealed partial class CustomerModuleManagerViewModel : ObservableObject
{
    private const string ModulePagePrefix = "module:";

    private readonly string _path;
    private readonly IModuleRegistry _registry;
    private readonly IPageRegistry _pages;
    private readonly MainViewModel _sidebar;
    private readonly CustomerModuleRuntime? _runtime;
    private readonly Action? _exitAfterRestart;
    private readonly List<CustomerModuleDefinition> _definitions = new();

    /// <summary>正在编辑的原标识（空=新建）。</summary>
    private string _editingId = string.Empty;

    /// <summary>待二次确认删除的标识（防误删：点两次才生效）。</summary>
    private string _pendingDeleteId = string.Empty;

    /// <summary>构造管理页 VM。</summary>
    /// <param name="path">定义文件全路径（保存目标）。</param>
    /// <param name="registry">模块注册表（运行期注册/注销）。</param>
    /// <param name="pages">页面注册表（模块页增删）。</param>
    /// <param name="sidebar">侧栏 VM（重建分组数据）。</param>
    /// <param name="runtime">自定义模块运行时（null=页面只读展示）。</param>
    /// <param name="initial">初始定义集（通常为启动时加载的目录）。</param>
    /// <param name="exitAfterRestart">
    /// 以管理员重启成功后结束当前实例（组合根注入；null=只拉起新实例）。
    /// 说明：编辑页勾选「需要管理员权限」时即出现重启入口——用户不需要先保存、
    /// 再去模块页找按钮，这正是"勾选后重启获取 UAC"的落点。
    /// </param>
    public CustomerModuleManagerViewModel(
        string path,
        IModuleRegistry registry,
        IPageRegistry pages,
        MainViewModel sidebar,
        CustomerModuleRuntime? runtime = null,
        IEnumerable<CustomerModuleDefinition>? initial = null,
        Action? exitAfterRestart = null)
    {
        _path = path ?? string.Empty;
        _registry = registry;
        _pages = pages;
        _sidebar = sidebar;
        _runtime = runtime;
        _exitAfterRestart = exitAfterRestart;
        if (initial is not null)
            _definitions.AddRange(initial);
        RefreshModules();
        _status = _definitions.Count == 0 ? UiStrings.CustomerManagerEmpty : string.Empty;
    }

    /// <summary>已定义模块（管理页左栏）。</summary>
    public ObservableCollection<CustomerModuleRow> Modules { get; } = new();

    /// <summary>是否有已定义模块（空列表提示显隐）。</summary>
    public bool HasModules => Modules.Count > 0;

    /// <summary>编辑中的执行项行。</summary>
    public ObservableCollection<CustomerItemEditorViewModel> EditItems { get; } = new();

    /// <summary>当前选中的模块行。</summary>
    [ObservableProperty]
    private CustomerModuleRow? _selectedModule;

    /// <summary>编辑区是否展开。</summary>
    [ObservableProperty]
    private bool _isEditorOpen;

    /// <summary>编辑标题（新建/编辑）。</summary>
    [ObservableProperty]
    private string _editorTitle = string.Empty;

    /// <summary>模块标识。</summary>
    [ObservableProperty]
    private string _editId = string.Empty;

    /// <summary>模块显示名。</summary>
    [ObservableProperty]
    private string _editLabel = string.Empty;

    /// <summary>互斥运行（同一时刻只允许一个执行项）。</summary>
    [ObservableProperty]
    private bool _editOnlyRunOne;

    /// <summary>模块级配置文件（每行「名称|路径」，名称可省）。</summary>
    [ObservableProperty]
    private string _editConfigPaths = string.Empty;

    /// <summary>模块级日志文件（每行「名称|路径」，名称可省）。</summary>
    [ObservableProperty]
    private string _editLogPaths = string.Empty;

    /// <summary>状态行（结果/问题提示）。</summary>
    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>定义文件路径（界面展示；空=不可保存）。</summary>
    public string DefinitionPath => _path;

    /// <summary>
    /// 是否显示「以管理员身份重启」入口：编辑器开着、至少一个执行项勾了「需要管理员权限」，
    /// 且当前是"可提权但未提权"的状态。
    /// </summary>
    public bool CanRestartElevated
        => IsEditorOpen
           && _runtime is not null
           && _runtime.ElevationStatus == ElevationStatus.NotElevated
           && EditItems.Any(item => item.IsSudo);

    /// <summary>以管理员身份重启应用（新实例起来后由组合根退出当前实例）。</summary>
    [RelayCommand]
    private void RestartElevated()
    {
        if (!CanRestartElevated || _runtime is null)
            return;
        if (_runtime.TryRestartElevated())
            _exitAfterRestart?.Invoke();
    }

    // 切换选中行 → 清掉"待确认删除"状态（避免误删另一个模块）。
    partial void OnSelectedModuleChanged(CustomerModuleRow? value) => _pendingDeleteId = string.Empty;

    // 编辑区开关会改变「重启获取管理员权限」入口的可见性。
    partial void OnIsEditorOpenChanged(bool value) => OnPropertyChanged(nameof(CanRestartElevated));

    /// <summary>新建：打开空编辑器。</summary>
    [RelayCommand]
    private void New()
    {
        _editingId = string.Empty;
        EditId = string.Empty;
        EditLabel = string.Empty;
        EditOnlyRunOne = false;
        EditConfigPaths = string.Empty;
        EditLogPaths = string.Empty;
        EditItems.Clear();
        EditItems.Add(NewItemRow());
        OnPropertyChanged(nameof(CanRestartElevated));
        EditorTitle = UiStrings.CustomerEditorNew;
        IsEditorOpen = true;
        Status = string.Empty;
    }

    /// <summary>编辑选中的模块。</summary>
    [RelayCommand]
    private void Edit()
    {
        if (SelectedModule is null)
        {
            Status = UiStrings.CustomerNoSelection;
            return;
        }
        var module = _definitions.FirstOrDefault(d => d.Id == SelectedModule.Id);
        if (module is null)
        {
            Status = UiStrings.CustomerNoSelection;
            return;
        }

        _editingId = module.Id;
        EditId = module.Id;
        EditLabel = module.Label;
        EditOnlyRunOne = module.IsOnlyRunOne;
        EditConfigPaths = CustomerPathText.Format(module.ConfigPaths);
        EditLogPaths = CustomerPathText.Format(module.LogPaths);
        EditItems.Clear();
        foreach (var item in module.Items)
            EditItems.Add(NewItemRow(CustomerItemEditorViewModel.From(item)));
        if (EditItems.Count == 0)
            EditItems.Add(NewItemRow());
        OnPropertyChanged(nameof(CanRestartElevated));
        EditorTitle = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerEditorEdit, module.Label);
        IsEditorOpen = true;
        Status = string.Empty;
    }

    /// <summary>删除选中的模块（二次点击确认）。</summary>
    [RelayCommand]
    private void Delete()
    {
        if (SelectedModule is null)
        {
            Status = UiStrings.CustomerNoSelection;
            return;
        }
        var row = SelectedModule;
        if (!string.Equals(_pendingDeleteId, row.Id, StringComparison.Ordinal))
        {
            _pendingDeleteId = row.Id;
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerConfirmDelete, row.Label);
            return;
        }

        var remaining = _definitions.Where(d => d.Id != row.Id).ToList();
        if (!TrySave(remaining, out var error))
        {
            Status = error;
            return;
        }

        _definitions.Clear();
        _definitions.AddRange(remaining);
        ApplyRuntimeRemoval(row.Id);
        _pendingDeleteId = string.Empty;
        RefreshModules();
        Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerDeleted, row.Label);
    }

    /// <summary>保存编辑（校验 → 落盘 → 注册表/页面/侧栏即时生效）。</summary>
    [RelayCommand]
    private void Save()
    {
        var draft = CustomerModuleRules.Normalize(BuildDraft());
        var issues = CustomerModuleRules.Validate(draft);
        if (issues.Count > 0)
        {
            Status = string.Format(
                CultureInfo.CurrentCulture,
                UiStrings.CustomerValidateFailed,
                string.Join(" / ", issues.Select(i => Describe(i.Code)).Distinct(StringComparer.Ordinal)));
            return;
        }

        // 标识冲突：注册表里已有同 flag 且不是"正在编辑的这一条"。
        // 注意 existing.IsCustomer=false 也要拦：手工 JSON 里与内置模块同名的条目启动时会被跳过，
        // 编辑它并保存时不能因为"就是这一条"而放行——注册必失败、重启后仍会被跳过。
        var existing = _registry.Resolve(draft.Flag);
        var editingSame = !string.IsNullOrEmpty(_editingId)
            && string.Equals(_editingId, draft.Id, StringComparison.OrdinalIgnoreCase);
        if (existing is not null && (!editingSame || !existing.IsCustomer))
        {
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerIdTaken, draft.Id);
            return;
        }

        var next = _definitions.Where(d => d.Id != _editingId).ToList();
        if (next.Any(d => string.Equals(d.Id, draft.Id, StringComparison.OrdinalIgnoreCase)))
        {
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerIdTaken, draft.Id);
            return;
        }
        next.Add(draft);
        if (!TrySave(next, out var error))
        {
            Status = error;
            return;
        }

        // 落盘成功后才改运行时：先注销旧标识（改名时旧 id 也要清），再注册新描述符。
        if (!string.IsNullOrEmpty(_editingId))
            ApplyRuntimeRemoval(_editingId);
        _definitions.Clear();
        _definitions.AddRange(next);
        try
        {
            _registry.RegisterExtension(draft.ToDescriptor());
        }
        catch (DomainException)
        {
            // 磁盘已更新但运行时注册被拒（同标识的官方模块抢先注册）：提示重启，不谎报成功。
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerApplyFailed, draft.Id);
            return;
        }
        RegisterPage(draft);
        _editingId = draft.Id;
        RefreshModules(selectId: draft.Id);
        IsEditorOpen = false;
        Status = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerSaved, draft.Label);
    }

    /// <summary>取消编辑（不改任何状态）。</summary>
    [RelayCommand]
    private void Cancel()
    {
        IsEditorOpen = false;
        _editingId = string.Empty;
        Status = string.Empty;
    }

    /// <summary>追加一个空执行项行。</summary>
    [RelayCommand]
    private void AddItem() => EditItems.Add(NewItemRow());

    // ---- 内部装配 ----

    // 新建编辑行并挂上移除回调（行内按钮自己消失，无需 XAML 跨层找父 VM）。
    // 同时盯住 IsSudo：勾选/取消勾选决定「以管理员身份重启」入口是否出现。
    private CustomerItemEditorViewModel NewItemRow(CustomerItemEditorViewModel? row = null)
    {
        var item = row ?? new CustomerItemEditorViewModel();
        item.RemoveRequested = target =>
        {
            EditItems.Remove(target);
            OnPropertyChanged(nameof(CanRestartElevated));
        };
        item.PropertyChanged += OnEditItemPropertyChanged;
        return item;
    }

    private void OnEditItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CustomerItemEditorViewModel.IsSudo))
            OnPropertyChanged(nameof(CanRestartElevated));
    }

    private CustomerModuleDefinition BuildDraft() => new()
    {
        Id = EditId,
        Label = EditLabel,
        IsOnlyRunOne = EditOnlyRunOne,
        Items = EditItems.Select(i => i.ToDefinition()).ToArray(),
        ConfigPaths = CustomerPathText.Parse(EditConfigPaths),
        LogPaths = CustomerPathText.Parse(EditLogPaths),
    };

    private bool TrySave(IReadOnlyList<CustomerModuleDefinition> modules, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrEmpty(_path))
        {
            error = UiStrings.CustomerNoDefinitionPath;
            return false;
        }
        if (modules.Count > CustomerModuleRules.MaxModules)
        {
            error = string.Format(
                CultureInfo.CurrentCulture, UiStrings.CustomerValidateFailed, UiStrings.CustomerIssueTooMany);
            return false;
        }
        try
        {
            CustomerModuleStore.Save(_path, modules);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerSaveFailed, ex.Message);
            return false;
        }
    }

    // 运行时移除：注销注册表 + 页面，再让侧栏按注册表重建（顺序不可倒：侧栏读的是注册表快照）。
    private void ApplyRuntimeRemoval(string id)
    {
        _registry.TryUnregisterExtension(new ModuleFlag(id));
        _pages.Unregister(ModulePagePrefix + id);
        _sidebar.Reload(_registry.All);
    }

    private void RegisterPage(CustomerModuleDefinition module)
    {
        var descriptor = module.ToDescriptor();
        _pages.Register(new PageDescriptor
        {
            Id = ModulePagePrefix + module.Id,
            Title = module.Label,
            Icon = "🧩",
            Group = "modules",
            Category = ModuleCategory.Other,
            Flag = module.Flag,
            Order = descriptor.Order,
            Factory = () => new CustomerModulePage(module, _runtime),
        });
        _sidebar.Reload(_registry.All);
    }

    private void RefreshModules(string? selectId = null)
    {
        var keep = selectId ?? SelectedModule?.Id;
        Modules.Clear();
        foreach (var module in _definitions.OrderBy(d => d.Label, StringComparer.CurrentCulture))
            Modules.Add(new CustomerModuleRow(module.Id, module.Label, module.Items.Count));

        // 尽量保持原选中；原选中已不存在（删除/改名）时回退到首项，保证编辑入口可用。
        var target = Modules.FirstOrDefault(m => string.Equals(m.Id, keep, StringComparison.OrdinalIgnoreCase))
            ?? Modules.FirstOrDefault();
        SelectedModule = target;
        OnPropertyChanged(nameof(HasModules));
    }

    // 问题码 → 文案（多个码归并到同一提示，用户不需要记枚举名）。
    private static string Describe(CustomerModuleIssueCode code) => code switch
    {
        CustomerModuleIssueCode.EmptyModuleId or CustomerModuleIssueCode.InvalidModuleId => UiStrings.CustomerIssueId,
        CustomerModuleIssueCode.DuplicateModuleId => UiStrings.CustomerIssueDuplicate,
        CustomerModuleIssueCode.EmptyLabel => UiStrings.CustomerIssueLabel,
        CustomerModuleIssueCode.InvalidItemId or CustomerModuleIssueCode.DuplicateItemId => UiStrings.CustomerIssueItemId,
        CustomerModuleIssueCode.EmptyCommand or CustomerModuleIssueCode.EmptyCommandFile => UiStrings.CustomerIssueCommand,
        CustomerModuleIssueCode.TooManyItems or CustomerModuleIssueCode.TooManyModules => UiStrings.CustomerIssueTooMany,
        _ => code.ToString(),
    };
}
