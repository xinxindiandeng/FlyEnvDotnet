using FluentAssertions;
using FlyEnv.Application.Terminal;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Ui.ViewModels;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 内嵌终端 VM（XTerm 类交互执行）：启动回显、逐行输出、stdin 发送、退出状态、缓冲上限。
/// 这些断言覆盖"终端看起来在工作"的最小完整链路；真实进程行为由 Infrastructure 层负责验证。
/// </summary>
public class TerminalViewModelTests
{
    [Fact]
    public async Task Start_echoes_command_and_reports_pid()
    {
        var host = new FakeHost();
        var vm = CreateVm(host, "app --verbose");

        await vm.StartCommand.ExecuteAsync(null);

        vm.IsRunning.Should().BeTrue();
        vm.Pid.Should().Be(777);
        vm.Output.Should().Contain("> app --verbose");
        vm.Status.Should().Be(string.Format(UiStrings.TerminalRunningPid, 777));
    }

    [Fact]
    public async Task Output_lines_are_appended_in_order()
    {
        var host = new FakeHost();
        var vm = CreateVm(host, "app");
        await vm.StartCommand.ExecuteAsync(null);

        host.Emit("line-1");
        host.Emit("line-2");

        vm.Output.Should().EndWith("line-1\nline-2");
    }

    [Fact]
    public async Task Send_writes_line_and_clears_input()
    {
        var host = new FakeHost();
        var vm = CreateVm(host, "app");
        await vm.StartCommand.ExecuteAsync(null);

        vm.InputLine = "y";
        vm.SendCommand.Execute(null);

        host.Process.Written.Should().Equal("y");
        vm.InputLine.Should().BeEmpty();
        vm.Output.Should().EndWith("y", "终端必须回显用户输入");
    }

    [Fact]
    public async Task Send_is_ignored_before_start()
    {
        var host = new FakeHost();
        var vm = CreateVm(host, "app");

        vm.InputLine = "hello";
        vm.SendCommand.Execute(null);

        host.Process.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task Exit_marks_stopped_and_reports_code()
    {
        var host = new FakeHost();
        var vm = CreateVm(host, "app");
        await vm.StartCommand.ExecuteAsync(null);

        host.Exit(2);

        vm.IsRunning.Should().BeFalse();
        vm.Pid.Should().Be(0);
        vm.Status.Should().Be(string.Format(UiStrings.TerminalExited, 2));
        vm.Output.Should().Contain(string.Format(UiStrings.TerminalExited, 2));
    }

    [Fact]
    public async Task Clear_empties_output_but_keeps_session()
    {
        var host = new FakeHost();
        var vm = CreateVm(host, "app");
        await vm.StartCommand.ExecuteAsync(null);
        host.Emit("noise");

        vm.ClearCommand.Execute(null);

        vm.Output.Should().BeEmpty();
        vm.IsRunning.Should().BeTrue();
        host.Process.Killed.Should().BeFalse();
    }

    [Fact]
    public async Task Start_failure_is_surfaced_as_output_line()
    {
        var vm = CreateVm(new ThrowingHost(), "nope");

        await vm.StartCommand.ExecuteAsync(null);

        vm.IsRunning.Should().BeFalse();
        vm.Output.Should().Contain(string.Format(UiStrings.TerminalStartFailed, string.Empty).TrimEnd('：', ':'));
        vm.Status.Should().Contain("boom");
    }

    [Fact]
    public async Task Output_is_trimmed_to_cap_keeping_newest_lines()
    {
        var host = new FakeHost();
        var vm = CreateVm(host, "app");
        await vm.StartCommand.ExecuteAsync(null);

        var chunk = new string('x', 1000);
        for (var i = 0; i < 300; i++)
            host.Emit(chunk + "-" + i);

        vm.Output.Length.Should().BeLessThanOrEqualTo(TerminalViewModel.MaxOutputChars);
        vm.Output.Should().Contain("-299", "最新的输出必须在缓冲里");
        vm.Output.Should().NotContain("-0\n", "最老的输出应被裁掉");
    }

    private static TerminalViewModel CreateVm(IInteractiveProcessHost host, string command)
        => new(new TerminalSessionFactory(host), "Demo · run", command, post: action => action());

    // ---- 测试替身 ----
    private sealed class FakeHost : IInteractiveProcessHost
    {
        private Action<string>? _onOutput;
        private Action<int>? _onExit;

        public FakeProcess Process { get; } = new();

        public IInteractiveProcess Start(CommandRequest request, Action<string> onOutput, Action<int> onExit)
        {
            _onOutput = onOutput;
            _onExit = onExit;
            return Process;
        }

        public void Emit(string line) => _onOutput?.Invoke(line);

        public void Exit(int code)
        {
            Process.Running = false;
            _onExit?.Invoke(code);
        }
    }

    private sealed class ThrowingHost : IInteractiveProcessHost
    {
        public IInteractiveProcess Start(CommandRequest request, Action<string> onOutput, Action<int> onExit)
            => throw new InvalidOperationException("boom");
    }

    private sealed class FakeProcess : IInteractiveProcess
    {
        public List<string> Written { get; } = new();

        public bool Killed { get; private set; }

        public bool Running { get; set; } = true;

        public int Pid => 777;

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
