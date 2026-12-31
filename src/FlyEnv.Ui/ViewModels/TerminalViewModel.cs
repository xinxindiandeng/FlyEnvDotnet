using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Terminal;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 内嵌终端 VM（对齐 demo 的 XTermExecDialog）。
/// 与一次性执行（<see cref="CustomerExecItemViewModel"/>）的区别：进程不退出，
/// stdin 保持可写，输出逐行实时追加——因此输出区是**有上限的滚动缓冲**，
/// 不能让长跑的进程把内存吃穿（保留末尾 20 万字符，按行边界截断）。
/// </summary>
public sealed partial class TerminalViewModel : ObservableObject, IDisposable
{
    /// <summary>输出缓冲上限（字符数）。</summary>
    public const int MaxOutputChars = 200_000;

    private readonly TerminalSessionFactory? _factory;
    private readonly string? _workingDirectory;
    private readonly Action<Action> _post;
    private readonly StringBuilder _buffer = new();

    // 是否已有一次 Output 发布在途（合并同批多行，避免逐行 ToString；受 _buffer 锁保护）。
    private bool _publishPending;

    private TerminalSession? _session;
    private bool _disposed;

    /// <summary>构造终端 VM。</summary>
    /// <param name="factory">会话工厂（null=只读占位，常用于设计/单测）。</param>
    /// <param name="title">窗口标题（通常是"模块 · 执行项"）。</param>
    /// <param name="commandLine">要执行的命令行。</param>
    /// <param name="workingDirectory">工作目录（null=沿用宿主）。</param>
    /// <param name="post">UI 线程调度（默认 Avalonia Dispatcher；单测可传直通实现）。</param>
    public TerminalViewModel(
        TerminalSessionFactory? factory,
        string title,
        string commandLine,
        string? workingDirectory = null,
        Action<Action>? post = null)
    {
        _factory = factory;
        _workingDirectory = workingDirectory;
        _post = post ?? (action => Dispatcher.UIThread.Post(action));
        Title = title;
        CommandLine = commandLine;
        _status = commandLine.Length == 0 ? UiStrings.CustomerEmpty : commandLine;
    }

    /// <summary>窗口标题。</summary>
    public string Title { get; }

    /// <summary>被执行的命令行（窗口顶部展示，便于核对）。</summary>
    public string CommandLine { get; }

    /// <summary>终端输出（滚动缓冲）。</summary>
    [ObservableProperty]
    private string _output = string.Empty;

    /// <summary>输入行（回车/发送 → 写入进程 stdin）。</summary>
    [ObservableProperty]
    private string _inputLine = string.Empty;

    /// <summary>状态行（命令行 / 运行态 / 退出码）。</summary>
    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>是否运行中。</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <summary>进程 PID（0=未启动/已退出）。</summary>
    [ObservableProperty]
    private int _pid;

    /// <summary>启动进程（重复调用先停旧的）。</summary>
    [RelayCommand]
    private async Task StartAsync()
    {
        if (_factory is null)
        {
            AppendLine(UiStrings.CustomerNoPath);
            return;
        }

        if (_session is not null)
            await StopAsync().ConfigureAwait(true);

        var session = _factory.Start(CommandLine, OnProcessOutput, OnProcessExit, _workingDirectory);
        if (!session.Started)
        {
            AppendLine(string.Format(CultureInfo.CurrentCulture, UiStrings.TerminalStartFailed, session.Error));
            Status = session.Error;
            return;
        }

        _session = session;
        Pid = session.Pid;
        IsRunning = true;
        Status = string.Format(CultureInfo.CurrentCulture, UiStrings.TerminalRunningPid, session.Pid);
        // 终端惯例：把命令行本身回显一行，用户才知道会话在跑什么。
        AppendLine("> " + CommandLine);
    }

    /// <summary>发送输入行（空行也发——很多交互程序用空回车确认）。</summary>
    [RelayCommand]
    private void Send()
    {
        if (_session is null || !_session.IsRunning)
            return;

        var line = InputLine;
        _session.Send(line);
        // 回显：终端必须让用户看见自己送进去的内容（尤其是密码式交互看不到的场合）。
        AppendLine(line);
        InputLine = string.Empty;
    }

    /// <summary>停止进程树。</summary>
    [RelayCommand]
    private async Task StopAsync()
    {
        var session = _session;
        _session = null;
        if (session is null)
        {
            IsRunning = false;
            return;
        }

        try
        {
            await session.StopAsync(CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // 终端是原始 I/O 面板（等价于 SSH 输出），正文一律直出，不做本地化包装；
            // 这一处是状态文案策略的唯一例外，`ui-raw` 标记让闸门放行（见 FailureTextTests）。
            AppendLine(ex.Message); // ui-raw
        }
        finally
        {
            session.Dispose();
            IsRunning = false;
            Pid = 0;
            Status = UiStrings.CustomerStopped;
        }
    }

    /// <summary>清屏（只清缓冲，不影响进程）。</summary>
    [RelayCommand]
    private void Clear()
    {
        _buffer.Clear();
        Output = string.Empty;
    }

    /// <summary>释放（停进程 + 释放会话）。</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var session = _session;
        _session = null;
        if (session is null)
            return;

        try { session.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); }
        catch (Exception) { /* 关闭路径不抛 */ }
        session.Dispose();
    }

    // 进程输出（工作线程）→ 切回 UI 线程追加。
    private void OnProcessOutput(string line) => _post(() => AppendLine(line));

    // 进程退出（工作线程）→ 切回 UI 线程更新状态。
    private void OnProcessExit(int exitCode) => _post(() =>
    {
        IsRunning = false;
        Pid = 0;
        AppendLine(string.Format(CultureInfo.CurrentCulture, UiStrings.TerminalExited, exitCode));
        Status = string.Format(CultureInfo.CurrentCulture, UiStrings.TerminalExited, exitCode);
    });

    // 追加一行并做上限裁剪。
    // 性能要点：Output 是整串属性，每行都 _buffer.ToString() 会退化成 O(n²)
    // （200k 上限 × 500 行/秒 ≈ 100 MB/s 的字符串分配）。
    // 这里把"整串发布"合并成每批一次：已有待发布就不再安排新的，等 UI 线程那次统一复制。
    private void AppendLine(string line)
    {
        bool publish;
        lock (_buffer)
        {
            if (_buffer.Length > 0)
                _buffer.Append('\n');
            _buffer.Append(line);
            TrimOverflowLocked();

            publish = !_publishPending;
            if (publish)
                _publishPending = true;
        }

        if (publish)
            _post(PublishOutput);
    }

    // 在 UI 线程把缓冲整串发布到 Output（本批只做一次复制）。
    private void PublishOutput()
    {
        string text;
        lock (_buffer)
        {
            text = _buffer.ToString();
            _publishPending = false;
        }

        Output = text;
    }

    // 超上限时裁到上限的一半（按行边界）：
    // 每行裁一次会因 StringBuilder.Remove(0, n) 搬移整块内存而变成 O(n)；
    // 一次多裁一些，可把搬移摊薄到每 ~10 万字符一次。
    private void TrimOverflowLocked()
    {
        if (_buffer.Length <= MaxOutputChars)
            return;

        var cut = _buffer.Length - MaxOutputChars / 2; // 目标保留量 ≈ 上限的一半
        var i = cut;
        while (i < _buffer.Length && _buffer[i] != '\n')
            i++;
        if (i < _buffer.Length)
            i++; // 跳过换行，避免留下半行
        _buffer.Remove(0, i);
    }
}
