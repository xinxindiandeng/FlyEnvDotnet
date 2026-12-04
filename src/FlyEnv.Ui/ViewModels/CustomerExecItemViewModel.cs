using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Execution;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 自定义模块执行项 VM（一行 = 一条命令或一个受管服务）。
/// 一次性项走「执行」（等退出并回显输出）；服务项走「启动/停止」（不等待退出，按 PID 杀树）。
/// </summary>
public sealed partial class CustomerExecItemViewModel : ObservableObject
{
    private readonly CustomerModuleDefinition _module;
    private readonly CustomerModuleRuntime? _runtime;
    private readonly Action<string> _report;

    /// <summary>构造执行项 VM。</summary>
    /// <param name="module">所属模块定义。</param>
    /// <param name="item">执行项定义。</param>
    /// <param name="runtime">运行时（null=只读，按钮禁用）。</param>
    /// <param name="report">输出回调（父 VM 汇总到输出区）。</param>
    public CustomerExecItemViewModel(
        CustomerModuleDefinition module,
        CustomerModuleExecItemDefinition item,
        CustomerModuleRuntime? runtime,
        Action<string> report)
    {
        _module = module;
        _runtime = runtime;
        _report = report;
        Definition = item;
        _status = item.IsService ? UiStrings.CustomerStopped : string.Empty;
        RefreshState();
    }

    /// <summary>执行项定义（数据源）。</summary>
    public CustomerModuleExecItemDefinition Definition { get; }

    /// <summary>显示名（空=标识）。</summary>
    public string Name => string.IsNullOrWhiteSpace(Definition.Name) ? Definition.Id : Definition.Name;

    /// <summary>说明文字。</summary>
    public string Comment => Definition.Comment;

    /// <summary>是否显示说明行。</summary>
    public bool HasComment => !string.IsNullOrWhiteSpace(Definition.Comment);

    /// <summary>命令预览（文件型显示脚本路径）。</summary>
    public string CommandText => Definition.CommandType == CustomerCommandType.File
        ? Definition.CommandFile
        : Definition.Command;

    /// <summary>是否受管服务。</summary>
    public bool IsService => Definition.IsService;

    /// <summary>一次性项才可「执行」。</summary>
    public bool CanRun => !IsService && _runtime is not null;

    /// <summary>需要提权（界面显示「管理员」徽标）。</summary>
    public bool IsSudo => Definition.IsSudo;

    /// <summary>
    /// 徽标文案：区分「已是管理员」「执行时会弹 UAC」「当前平台不支持」三种状态。
    /// 修复前界面上没有任何标记，用户勾了「需要管理员权限」也只能靠命令失败去猜。
    /// </summary>
    public string SudoText
    {
        get
        {
            if (!IsSudo)
                return string.Empty;
            return _runtime?.ElevationStatus switch
            {
                ElevationStatus.Elevated => UiStrings.CustomerSudoBadge,
                ElevationStatus.NotElevated => UiStrings.CustomerSudoBadgePending,
                _ => UiStrings.CustomerSudoBadgeUnsupported,
            };
        }
    }

    /// <summary>状态文本（服务项：运行中/已停止）。</summary>
    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>是否运行中（服务项）。</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <summary>是否忙碌（禁用按钮防重复点击）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>刷新运行态（服务项按 PID 存活判定）。</summary>
    public void RefreshState()
    {
        if (!IsService)
            return;
        IsRunning = _runtime?.IsRunning(_module, Definition) ?? false;
        Status = IsRunning ? UiStrings.CustomerRunning : UiStrings.CustomerStopped;
    }

    // 一次性执行：等退出 + 回显 stdout/stderr/退出码。
    [RelayCommand]
    private async Task RunAsync()
    {
        if (!CanRun || IsBusy)
            return;
        IsBusy = true;
        try
        {
            var result = await _runtime!.RunOnceAsync(Definition, CancellationToken.None).ConfigureAwait(true);
            var text = string.Format(
                CultureInfo.CurrentCulture,
                "$ {0}{1}{2}{3}[exit {4}]",
                CommandText,
                Environment.NewLine,
                result.StandardOutput,
                result.StandardError,
                result.ExitCode);
            _report(text);
        }
        catch (Exception ex)
        {
            _report(string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerLoadFailed, ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // 启动服务：不等待退出，回报 PID。
    [RelayCommand]
    private async Task StartAsync()
    {
        if (_runtime is null || IsBusy)
            return;
        IsBusy = true;
        try
        {
            var result = await _runtime.StartServiceAsync(_module, Definition, CancellationToken.None).ConfigureAwait(true);
            _report(result.Started
                ? string.Format(CultureInfo.CurrentCulture, "{0} → pid {1}", Name, result.Pid)
                : string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerLoadFailed, result.Error));
        }
        catch (Exception ex)
        {
            _report(string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerLoadFailed, ex.Message));
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }

    // 停止服务：按 PID 杀树。
    [RelayCommand]
    private async Task StopAsync()
    {
        if (_runtime is null || IsBusy)
            return;
        IsBusy = true;
        try
        {
            await _runtime.StopServiceAsync(_module, Definition, CancellationToken.None).ConfigureAwait(true);
            _report(string.Format(CultureInfo.CurrentCulture, "{0} → {1}", Name, UiStrings.CustomerStopped));
        }
        catch (Exception ex)
        {
            _report(string.Format(CultureInfo.CurrentCulture, UiStrings.CustomerLoadFailed, ex.Message));
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }
}
