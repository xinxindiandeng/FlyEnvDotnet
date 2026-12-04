using System.IO;
using System.Text;
using FluentAssertions;
using FlyEnv.Application.Terminal;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 终端会话工厂：命令行 → 参数数组的切分与失败收敛。
/// 关键约束（FLY-RED-4）：终端也**不得**把命令行交给 shell —— 引号只在这个切分器里被解释。
/// </summary>
public class TerminalSessionTests
{
    [Fact]
    public void Start_splits_command_line_into_argument_array()
    {
        var host = new RecordingHost();
        var factory = new TerminalSessionFactory(host);

        var session = factory.Start("nginx -g \"daemon off;\"", _ => { }, _ => { });

        session.Started.Should().BeTrue();
        host.Request.Should().NotBeNull();
        host.Request!.FileName.Should().Be("nginx");
        host.Request.Arguments.Should().Equal("-g", "daemon off;");
    }

    [Fact]
    public void Start_with_empty_command_returns_unstarted_session()
    {
        var host = new RecordingHost();
        var factory = new TerminalSessionFactory(host);

        var session = factory.Start("   ", _ => { }, _ => { });

        session.Started.Should().BeFalse();
        session.Error.Should().Be("command is empty");
        host.Request.Should().BeNull("空命令不应触发进程创建");
    }

    [Fact]
    public void Start_converts_host_failure_to_error_message()
    {
        var factory = new TerminalSessionFactory(new ThrowingHost());

        var session = factory.Start("missing-exe", _ => { }, _ => { });

        session.Started.Should().BeFalse();
        session.Error.Should().Contain("boom");
    }

    [Fact]
    public void Send_forwards_to_process_and_is_noop_when_not_started()
    {
        var host = new RecordingHost();
        var session = new TerminalSessionFactory(host).Start("app", _ => { }, _ => { });

        session.Send("yes");
        session.Send("q");

        host.Process.Written.Should().Equal("yes", "q");

        // 未启动会话：静默忽略（不抛）。
        var empty = new TerminalSessionFactory(host).Start("", _ => { }, _ => { });
        empty.Send("ignored");
    }

    [Fact]
    public async Task Stop_delegates_tree_kill()
    {
        var host = new RecordingHost();
        var session = new TerminalSessionFactory(host).Start("app", _ => { }, _ => { });

        await session.StopAsync(CancellationToken.None);

        host.Process.Killed.Should().BeTrue();
    }

    [Fact]
    public void Pid_and_running_state_follow_process()
    {
        var host = new RecordingHost();
        var session = new TerminalSessionFactory(host).Start("app", _ => { }, _ => { });

        session.Pid.Should().Be(4321);
        session.IsRunning.Should().BeTrue();
        host.Process.Running = false;
        session.IsRunning.Should().BeFalse();
    }

    [Fact(DisplayName = "端到端：命令行 → 真实子进程 → Send 回显 → 正常退出")]
    public async Task Start_end_to_end_with_real_process_echoes_input()
    {
        var factory = new TerminalSessionFactory(new InteractiveProcessHost());
        var lines = new List<string>();
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var session = factory.Start(
            EchoFixturePath,
            line => { lock (lines) lines.Add(line); },
            code => exit.TrySetResult(code));

        session.Started.Should().BeTrue($"夹具应启动成功，实际错误：{session.Error}");
        session.Error.Should().BeEmpty();
        session.Pid.Should().BePositive();
        session.IsRunning.Should().BeTrue();

        session.Send("ping");
        await WaitForLineAsync(lines, "echo:ping", TimeSpan.FromSeconds(30));

        session.Send("exit");
        var code = await WaitAsync(exit.Task, TimeSpan.FromSeconds(30));
        code.Should().Be(0);

        // 这条链路的价值：命令行字符串经同一套切分（引号/空格规则）交给真实进程，
        // 输入真的进了 stdin，输出真的从 stdout 按行回来。
        lock (lines)
            lines.Should().Equal("echo:ping");
    }

    /// <summary>回声夹具可执行文件（由 ProjectReference 复制到测试输出目录）。</summary>
    private static string EchoFixturePath
    {
        get
        {
            foreach (var name in new[] { "FlyEnv.EchoFixture.exe", "FlyEnv.EchoFixture" })
            {
                var path = Path.Combine(AppContext.BaseDirectory, name);
                if (File.Exists(path))
                    return path;
            }

            throw new FileNotFoundException(
                "找不到回声夹具 FlyEnv.EchoFixture——请确认 tests/FlyEnv.EchoFixture 已被构建并复制到测试输出目录");
        }
    }

    private static async Task WaitForLineAsync(List<string> lines, string expected, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            lock (lines)
            {
                if (lines.Contains(expected))
                    return;
            }

            await Task.Delay(20);
        }

        string actual;
        lock (lines)
            actual = string.Join(" | ", lines);

        throw new TimeoutException($"等待回显 \"{expected}\" 超时，已收到：{actual}");
    }

    private static async Task<int> WaitAsync(Task<int> task, TimeSpan timeout)
    {
        var completed = await Task.WhenAny(task, Task.Delay(timeout));
        if (completed != task)
            throw new TimeoutException("等待进程退出超时");
        return await task;
    }

    // ---- 测试替身 ----
    private sealed class RecordingHost : IInteractiveProcessHost
    {
        public RecordingProcess Process { get; } = new();

        public CommandRequest? Request { get; private set; }

        public IInteractiveProcess Start(CommandRequest request, Action<string> onOutput, Action<int> onExit)
        {
            Request = request;
            return Process;
        }
    }

    private sealed class ThrowingHost : IInteractiveProcessHost
    {
        public IInteractiveProcess Start(CommandRequest request, Action<string> onOutput, Action<int> onExit)
            => throw new IOException("boom");
    }

    private sealed class RecordingProcess : IInteractiveProcess
    {
        public List<string> Written { get; } = new();

        public bool Killed { get; private set; }

        public bool Running { get; set; } = true;

        public int Pid => 4321;

        public bool IsRunning => Running;

        public void WriteLine(string text) => Written.Add(text);

        public Task KillAsync(CancellationToken ct)
        {
            Killed = true;
            Running = false;
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }
}
