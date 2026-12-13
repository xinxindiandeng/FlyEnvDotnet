using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// CommandExecutionService 存活判定/退出等待契约测试（FUNC-01 真实启停配套）。
/// IsProcessAlive：真进程 true / 不存在 pid false / 非正 pid false。
/// WaitForExitAsync：非正 pid 立即返回（无进程可等待）。
/// </summary>
public class CommandExecutionServiceLivenessTests
{
    private readonly CommandExecutionService _service = new();

    [Fact(DisplayName = "IsProcessAlive：当前进程 → true")]
    public void IsProcessAlive_RunningProcess_ReturnsTrue()
    {
        _service.IsProcessAlive(Environment.ProcessId).Should().BeTrue();
    }

    [Fact(DisplayName = "IsProcessAlive：不存在的 pid → false")]
    public void IsProcessAlive_MissingProcess_ReturnsFalse()
    {
        // 一个几乎不可能被占用的高位 pid（进程表通常远小于此）；即便被占用也只是测试语义漂移。
        _service.IsProcessAlive(int.MaxValue - 1).Should().BeFalse();
    }

    [Theory(DisplayName = "IsProcessAlive：非正 pid → false")]
    [InlineData(0)]
    [InlineData(-1)]
    public void IsProcessAlive_NonPositivePid_ReturnsFalse(int pid)
    {
        _service.IsProcessAlive(pid).Should().BeFalse();
    }

    [Theory(DisplayName = "WaitForExitAsync：非正 pid 立即返回（不抛错、不挂起）")]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task WaitForExitAsync_NonPositivePid_CompletesImmediately(int pid)
    {
        var timeout = Task.Delay(2000);
        var done = await Task.WhenAny(_service.WaitForExitAsync(pid, CancellationToken.None), timeout);
        done.Should().NotBe(timeout, "实现不应挂起（应即时返回）");
        await done; // 确保无异常上抛
    }

    [Fact(DisplayName = "SpawnTreeAsync：给了 stderr 收集器 → 子进程秒退前打的话留在尾巴里")]
    public async Task SpawnTree_WithStderrTail_KeepsChildOutput()
    {
        // 这是「启动后立即退出」这句话能不能变成可排查错误的分界线：
        // 没有尾巴，nginx 的 [emerg] 就被排空任务丢掉了（CI 实测踩过）。
        var (exe, args) = StderrEchoingCommand("NGINX-EMERG-BIND-FAILED");
        var tail = new BoundedTextTail(1024);

        var pid = await _service.SpawnTreeAsync(
            new CommandRequest { FileName = exe, Arguments = args, StderrTail = tail },
            CancellationToken.None).ConfigureAwait(true);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline && !tail.Read().Contains("NGINX-EMERG", StringComparison.Ordinal))
            await Task.Delay(50).ConfigureAwait(true);

        tail.Read().Should().Contain("NGINX-EMERG-BIND-FAILED", "子进程写进 stderr 的内容必须被留住");

        // 写完即退：等它真的退出再判定，避免「刚写完还没退」的竞态。
        await _service.WaitForExitAsync(pid, CancellationToken.None).ConfigureAwait(true);
        _service.IsProcessAlive(pid).Should().BeFalse("子进程写完就退出");
    }

    [Fact(DisplayName = "SpawnTreeAsync（Windows）：子进程 stdout 落到日志文件而不是父进程管道")]
    public async Task SpawnTree_Windows_StdoutGoesToLogFile()
    {
        // 回归点（2026-12-12 实测）：stdout/stderr 若留在父进程的匿名管道里，一次性命令
        // （flyenv service start）退出后读端关闭，子进程再写就 badarg —— RabbitMQ 4.4.1
        // 因此卡死在启动阶段、5672 永不监听。修复后两个流都指向文件，尾巴由文件跟随取得。
        if (!OperatingSystem.IsWindows())
            return; // 非 Windows 仍走管道 + 排空，本条契约不适用。

        var tail = new BoundedTextTail(1024);
        var cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe"); // 必须绝对路径：包装后由 cmd 按 PATH 解析
        var pid = await _service.SpawnTreeAsync(
            new CommandRequest { FileName = cmdExe, Arguments = ["/c", "echo STDOUT-MARK"], StderrTail = tail },
            CancellationToken.None).ConfigureAwait(true);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline && !tail.Read().Contains("STDOUT-MARK", StringComparison.Ordinal))
            await Task.Delay(50).ConfigureAwait(true);

        tail.Read().Should().Contain("STDOUT-MARK", "stdout 必须进日志文件（旧实现只留 stderr 管道，这条会失败）");
        await _service.WaitForExitAsync(pid, CancellationToken.None).ConfigureAwait(true);
    }

    [Fact(DisplayName = "SpawnTreeAsync（Windows）：返回的 pid 指向服务本身而不是 cmd 包装")]
    public async Task SpawnTree_Windows_ReturnsServicePid()
    {
        // 日志重定向需要包一层 cmd；若把 cmd 的 pid 当服务 pid 返回，
        // `service pause` 只会挂住 cmd（服务照旧干活），存活监视也盯错对象。
        if (!OperatingSystem.IsWindows())
            return;

        var ping = System.IO.Path.Combine(Environment.SystemDirectory, "ping.exe");
        var pid = await _service.SpawnTreeAsync(
            new CommandRequest { FileName = ping, Arguments = ["-n", "10", "127.0.0.1"] },
            CancellationToken.None).ConfigureAwait(true);

        using (var service = Process.GetProcessById(pid))
            service.ProcessName.Should().Be("PING", "pid 必须是服务进程");

        await _service.KillTreeAsync(pid, CancellationToken.None).ConfigureAwait(true);
    }

    [Fact(DisplayName = "SpawnTreeAsync：不给收集器 → 不保留输出（默认行为不变）")]
    public async Task SpawnTree_WithoutTail_DoesNotThrow()
    {
        var (exe, args) = StderrEchoingCommand("NOISE");

        var act = async () => await _service.SpawnTreeAsync(
            new CommandRequest { FileName = exe, Arguments = args },
            CancellationToken.None).ConfigureAwait(true);

        await act.Should().NotThrowAsync();
    }

    // 造一个「往 stderr 写一行就退出」的命令：两种平台的 shell 都自带，不必依赖第三方工具。
    private static (string Exe, string[] Args) StderrEchoingCommand(string text)
        => OperatingSystem.IsWindows()
            ? ("cmd.exe", ["/c", $"echo {text} 1>&2"])
            : ("/bin/sh", ["-c", $"echo {text} 1>&2"]);
}
