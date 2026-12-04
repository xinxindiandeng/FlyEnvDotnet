using System.Diagnostics;
using System.Globalization;
using System.Text;
using FlyEnv.Core.Errors;

namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 交互式进程宿主的进程实现（内嵌终端用）。
/// 关键取舍：
/// ① stdout/stderr 用 <c>BeginOutputReadLine</c> 逐行读——终端必须"边跑边显示"，
///    不能用 ReadToEnd（会等到退出才有输出，等于变成批处理）；
/// ② 输入流只写不读，进程不读 stdin 时写入会抛 IOException，按"丢弃"处理而非报错
///    （用户多按一次回车不该让终端崩掉）；
/// ③ 退出与输出回调都在线程池线程上触发，UI 侧负责切回 UI 线程。
/// </summary>
public sealed class InteractiveProcessHost : IInteractiveProcessHost
{
    /// <inheritdoc />
    public IInteractiveProcess Start(CommandRequest request, Action<string> onOutput, Action<int> onExit)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onOutput);
        ArgumentNullException.ThrowIfNull(onExit);

        if (string.IsNullOrWhiteSpace(request.FileName))
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.command.emptyFile"),
                Message = InfrastructureStrings.CommandFileNameEmpty,
            });

        var psi = new ProcessStartInfo
        {
            FileName = request.FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in request.Arguments)
            psi.ArgumentList.Add(arg);
        if (request.WorkingDirectory is not null)
            psi.WorkingDirectory = request.WorkingDirectory;
        foreach (var (key, value) in request.Environment)
            psi.Environment[key] = value;

        var session = new Session(psi, onOutput, onExit);
        session.Start();
        return session;
    }

    // 一次交互会话（pid + 三条流 + 回调）。
    private sealed class Session : IInteractiveProcess
    {
        private readonly ProcessStartInfo _psi;
        private readonly Action<string> _onOutput;
        private readonly Action<int> _onExit;
        private readonly Process _process;

        // _pid / _disposed 会被 Start/Dispose（UI 线程）与 OnExited/OnData（线程池）并发访问，
        // 统一用 Volatile 读写：x64 上碰巧安全，ARM64 上则可能读到旧值（IsRunning 误报 false）。
        private int _pid;
        private bool _disposed;

        public Session(ProcessStartInfo psi, Action<string> onOutput, Action<int> onExit)
        {
            _psi = psi;
            _onOutput = onOutput;
            _onExit = onExit;
            _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        }

        public int Pid => Volatile.Read(ref _pid);

        public bool IsRunning
        {
            get
            {
                try { return Volatile.Read(ref _pid) > 0 && !_process.HasExited; }
                catch (InvalidOperationException) { return false; }
            }
        }

        public void Start()
        {
            try
            {
                _process.OutputDataReceived += OnData;
                _process.ErrorDataReceived += OnData;
                _process.Exited += OnExited;

                if (!_process.Start())
                    throw new InvalidOperationException("process.Start() returned false");

                Volatile.Write(ref _pid, _process.Id);
                _process.StandardInput.AutoFlush = true;
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
            }
            catch (Exception ex) when (ex is not InfrastructureException)
            {
                disposeQuietly();
                throw new InfrastructureException(new ErrorEnvelope
                {
                    Code = new ErrorCode("infra.command.spawnFailed"),
                    Message = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.SpawnTreeFailed, _psi.FileName),
                });
            }
        }

        public void WriteLine(string text)
        {
            if (Volatile.Read(ref _pid) <= 0 || Volatile.Read(ref _disposed))
                return;
            try
            {
                _process.StandardInput.WriteLine(text ?? string.Empty);
            }
            catch (IOException)
            {
                // 进程已关闭 stdin 或已退出：输入丢弃（终端表现为"发了没反应"，不打断会话）。
            }
            catch (InvalidOperationException)
            {
                // 同上（进程已退出；ObjectDisposedException 是其子类，一并覆盖）。
            }
        }

        public Task KillAsync(CancellationToken ct)
        {
            var pid = Volatile.Read(ref _pid);
            return pid <= 0 ? Task.CompletedTask : ProcessTreeHelper.KillTreeAsync(pid, ct);
        }

        public void Dispose()
        {
            if (Volatile.Read(ref _disposed))
                return;
            Volatile.Write(ref _disposed, true);
            disposeQuietly();
        }

        private void OnData(object? sender, DataReceivedEventArgs e)
        {
            if (e.Data is null)
                return; // 流结束标记（不是一行输出）
            try { _onOutput(e.Data); }
            catch (Exception) { /* 消费者异常不得影响进程读取 */ }
        }

        private void OnExited(object? sender, EventArgs e)
        {
            int code;
            try { code = _process.ExitCode; }
            catch (InvalidOperationException) { code = -1; }

            try { _onExit(code); }
            catch (Exception) { /* 同上 */ }
        }

        private void disposeQuietly()
        {
            try { _process.OutputDataReceived -= OnData; } catch (Exception) { }
            try { _process.ErrorDataReceived -= OnData; } catch (Exception) { }
            try { _process.Exited -= OnExited; } catch (Exception) { }
            try { _process.Dispose(); } catch (Exception) { }
        }
    }
}
