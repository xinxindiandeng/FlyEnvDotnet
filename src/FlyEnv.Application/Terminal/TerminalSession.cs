using System.Globalization;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Application.Terminal;

/// <summary>
/// 一次内嵌终端会话（XTerm 语义）：命令启动后 stdin 保持打开，输出逐行回调，可继续发送输入。
/// 启动失败不抛异常，改为携带 <see cref="Error"/> 的"空会话"——终端窗口应当显示错误行，
/// 而不是让调用方处理异常分支。
/// </summary>
public sealed class TerminalSession : IDisposable
{
    private readonly IInteractiveProcess? _process;
    private bool _disposed;

    internal TerminalSession(IInteractiveProcess? process, string error)
    {
        _process = process;
        Error = error;
    }

    /// <summary>是否已启动。</summary>
    public bool Started => _process is not null;

    /// <summary>启动失败原因（成功时为空）。</summary>
    public string Error { get; }

    /// <summary>进程 PID（0=未启动）。</summary>
    public int Pid => _process?.Pid ?? 0;

    /// <summary>是否仍在运行。</summary>
    public bool IsRunning => _process?.IsRunning == true;

    /// <summary>向进程标准输入发送一行（未启动时静默忽略）。</summary>
    /// <param name="line">一行文本。</param>
    public void Send(string line) => _process?.WriteLine(line);

    /// <summary>终止进程树。</summary>
    /// <param name="ct">取消令牌。</param>
    public Task StopAsync(CancellationToken ct)
        => _process?.KillAsync(ct) ?? Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _process?.Dispose();
    }
}

/// <summary>
/// 终端会话工厂（组合根注入）：把"命令行字符串"翻译成
/// <see cref="IInteractiveProcessHost"/> 需要的参数数组请求。
/// 解析复用 <see cref="CustomerCommandLine"/>，因此引号与空参数的规则与一次性执行完全一致
/// （同一套切分，避免"终端里能跑、按钮跑不了"这类不一致）。
/// </summary>
public sealed class TerminalSessionFactory
{
    private readonly IInteractiveProcessHost _host;

    /// <summary>构造工厂。</summary>
    /// <param name="host">交互式进程宿主（Infrastructure 实现）。</param>
    public TerminalSessionFactory(IInteractiveProcessHost host)
        => _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>
    /// 启动命令。
    /// </summary>
    /// <param name="commandLine">命令行（按引号感知切分，不经 shell）。</param>
    /// <param name="onOutput">输出行回调（工作线程）。</param>
    /// <param name="onExit">退出回调（工作线程）。</param>
    /// <param name="workingDirectory">工作目录（null=沿用宿主）。</param>
    /// <returns>会话（失败时 <see cref="TerminalSession.Started"/>=false 且带原因）。</returns>
    public TerminalSession Start(
        string commandLine,
        Action<string> onOutput,
        Action<int> onExit,
        string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(onOutput);
        ArgumentNullException.ThrowIfNull(onExit);

        var tokens = CustomerCommandLine.Split(commandLine);
        if (tokens.Count == 0)
            return new TerminalSession(null, "command is empty");

        var request = new CommandRequest
        {
            FileName = tokens[0],
            Arguments = tokens.Skip(1).ToArray(),
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory,
        };

        try
        {
            var process = _host.Start(request, onOutput, onExit);
            return new TerminalSession(process, string.Empty);
        }
        catch (Exception ex)
        {
            return new TerminalSession(
                null,
                string.Format(CultureInfo.InvariantCulture, "{0}: {1}", ex.GetType().Name, ex.Message));
        }
    }
}
