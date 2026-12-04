using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 交互式进程宿主（内嵌终端底座）的真实进程测试。
/// 覆盖：启动成功拿 PID、输出按行回调、退出码回调、写入不抛异常、重复 Dispose 安全，
/// 以及 <b>stdin 端到端</b>——用 <c>tests/FlyEnv.EchoFixture</c> 这个"读一行回一行"的自托管夹具，
/// 断言我们写进管道的字节真的被一个进程读到并按序回显（含 UTF-8 中文），而不是只断言"写进了进程对象"。
/// </summary>
public class InteractiveProcessHostTests
{
    [Fact(DisplayName = "stdin 端到端：写入的行被真实子进程读到并按序回显（含 UTF-8）")]
    public async Task WriteLine_reaches_child_stdin_and_is_echoed_in_order()
    {
        var host = new InteractiveProcessHost();
        var lines = new List<string>();
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var session = host.Start(
            new CommandRequest { FileName = EchoFixturePath },
            line => { lock (lines) lines.Add(line); },
            code => exit.TrySetResult(code));

        session.Pid.Should().BePositive("夹具进程应启动成功");

        // ① 第一轮：纯 ASCII。
        session.WriteLine("hello");
        await WaitForLineAsync(lines, "echo:hello", TimeSpan.FromSeconds(30));

        // ② 第二轮：UTF-8 中文 + 空格（验证 StandardInputEncoding/StandardOutputEncoding 一致，
        //    任一环节按 ANSI 编解码都会在这里变成问号或乱码）。
        session.WriteLine("世界 · utf8");
        await WaitForLineAsync(lines, "echo:世界 · utf8", TimeSpan.FromSeconds(30));

        // ③ 正常退出路径：夹具收到 exit 以 0 结束。
        session.WriteLine("exit");
        var code = await WaitAsync(exit.Task, TimeSpan.FromSeconds(30));
        code.Should().Be(0, "夹具收到 exit 应以 0 退出");

        // ④ 恰好两行回显、且顺序与写入一致（不多不少 → 没有重复投递，也没有丢行）。
        lock (lines)
            lines.Should().Equal("echo:hello", "echo:世界 · utf8");
    }

    [Fact(DisplayName = "启动真实进程 → 逐行输出 + 退出码回调")]
    public async Task Start_streams_output_and_reports_exit_code()
    {
        var host = new InteractiveProcessHost();
        var lines = new List<string>();
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var session = host.Start(
            new CommandRequest { FileName = "dotnet", Arguments = new[] { "--version" } },
            line => { lock (lines) lines.Add(line); },
            code => exit.TrySetResult(code));

        session.Pid.Should().BePositive("启动成功应拿到 PID");

        var code = await WaitAsync(exit.Task, TimeSpan.FromSeconds(60));
        code.Should().Be(0);

        // 进程退出后输出可能还在管道里，稍等回调落完。
        await WaitUntilAsync(() => { lock (lines) return lines.Count > 0; }, TimeSpan.FromSeconds(15));

        lock (lines)
        {
            lines.Should().NotBeEmpty("dotnet --version 一定有版本号输出");
            lines.Should().Contain(l => l.Contains('.', StringComparison.Ordinal), "版本号形如 10.0.x");
        }
    }

    [Fact(DisplayName = "空文件名 → InfrastructureException")]
    public void Start_with_empty_file_throws()
    {
        var host = new InteractiveProcessHost();

        var act = () => host.Start(new CommandRequest { FileName = " " }, _ => { }, _ => { });

        act.Should().Throw<FlyEnv.Core.Errors.InfrastructureException>();
    }

    [Fact(DisplayName = "进程不存在 → 启动失败抛 InfrastructureException")]
    public void Start_with_missing_executable_throws()
    {
        var host = new InteractiveProcessHost();

        var act = () => host.Start(
            new CommandRequest { FileName = "flyenv-no-such-executable-xyz" },
            _ => { },
            _ => { });

        act.Should().Throw<FlyEnv.Core.Errors.InfrastructureException>();
    }

    [Fact(DisplayName = "向未读 stdin 的进程写入不抛异常")]
    public async Task WriteLine_on_process_not_reading_stdin_does_not_throw()
    {
        var host = new InteractiveProcessHost();
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var session = host.Start(
            new CommandRequest { FileName = "dotnet", Arguments = new[] { "--version" } },
            _ => { },
            code => exit.TrySetResult(code));

        // 即使在进程已退出后写入也应静默丢弃（终端里用户多按回车不该崩）。
        await WaitAsync(exit.Task, TimeSpan.FromSeconds(60));
        var act = () => session.WriteLine("late input");
        act.Should().NotThrow();

        session.Dispose(); // 幂等释放
        session.IsRunning.Should().BeFalse();
    }

    /// <summary>回声夹具可执行文件（由 ProjectReference 复制到测试输出目录，与测试同目录）。</summary>
    private static string EchoFixturePath
    {
        get
        {
            // Windows 用 apphost .exe；其他平台是去扩展名的 apphost。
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

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(50);
        }
    }
}
