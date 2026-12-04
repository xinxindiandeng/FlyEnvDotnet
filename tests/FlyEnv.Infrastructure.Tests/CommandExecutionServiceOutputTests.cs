using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 命令执行"大输出"回归测试（2026-12-02 审计 P0）。
/// 背景：曾用「先 WaitForExitAsync、退出后再 ReadToEndAsync」的写法。子进程输出超过管道缓冲
/// （Windows 匿名管道默认 4 KiB，实测约 6.5 KB 起阻塞）时会写阻塞、永不退出，
/// 父进程只能等到软超时再树杀 —— 表现为"输出多的命令必假超时"。
/// 本组用例把这条路径钉死：大输出必须正常退出、超时判定仍要生效。
/// </summary>
public class CommandExecutionServiceOutputTests
{
    // 每行约 100 字符；5000 行 ≈ 500 KB，远超任何平台的管道缓冲。
    private const int BigLineCount = 5000;

    private const string Payload =
        "0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789";

    [Fact(DisplayName = "大输出：stdout 超 500KB 不得假超时（管道背压回归）")]
    public async Task RunAsync_LargeStdout_DoesNotTimeOut()
    {
        var service = new CommandExecutionService(new CommandExecutionOptions { SoftTimeoutSeconds = 30 });

        var result = await service.RunAsync(EchoLines(BigLineCount, toStderr: false), CancellationToken.None);

        result.TimedOut.Should().BeFalse("读流与等待必须并行；若串行会因管道背压卡到超时");
        result.ExitCode.Should().Be(0);
        // 输出被截断到 64 KiB（安全上限），但"能读到满额"就证明流没被背压卡住。
        result.StandardOutput.Length.Should().Be(64 * 1024);
    }

    [Fact(DisplayName = "大输出：stderr 超 500KB 不得假超时")]
    public async Task RunAsync_LargeStderr_DoesNotTimeOut()
    {
        var service = new CommandExecutionService(new CommandExecutionOptions { SoftTimeoutSeconds = 30 });

        var result = await service.RunAsync(EchoLines(BigLineCount, toStderr: true), CancellationToken.None);

        result.TimedOut.Should().BeFalse("stderr 与 stdout 是两条独立管道，都必须并行读");
        result.ExitCode.Should().Be(0);
        result.StandardError.Length.Should().Be(64 * 1024);
    }

    [Fact(DisplayName = "大输出：stdout 与 stderr 同时超 500KB 不得假超时")]
    public async Task RunAsync_LargeStdoutAndStderr_DoesNotTimeOut()
    {
        var service = new CommandExecutionService(new CommandExecutionOptions { SoftTimeoutSeconds = 30 });

        var request = OperatingSystem.IsWindows()
            ? new CommandRequest
            {
                FileName = "cmd.exe",
                Arguments =
                [
                    "/c",
                    $"for /L %i in (1,1,{BigLineCount}) do @(echo {Payload}& echo {Payload} 1>&2)",
                ],
            }
            : new CommandRequest
            {
                FileName = "/bin/sh",
                Arguments =
                [
                    "-c",
                    $"i=0; while [ $i -lt {BigLineCount} ]; do echo {Payload}; echo {Payload} 1>&2; i=$((i+1)); done",
                ],
            };

        var result = await service.RunAsync(request, CancellationToken.None);

        result.TimedOut.Should().BeFalse("两条流同时写满时最容易死锁");
        result.StandardOutput.Length.Should().Be(64 * 1024);
        result.StandardError.Length.Should().Be(64 * 1024);
    }

    [Fact(DisplayName = "超大输出（约 2MB）：读完丢弃，不超时且结果有上限")]
    public async Task RunAsync_HugeStdout_IsDrainedAndCapped()
    {
        var service = new CommandExecutionService(new CommandExecutionOptions { SoftTimeoutSeconds = 30 });

        // 20000 行 × 100 字符 ≈ 2 MB：远超 64 KiB 上限。
        var result = await service.RunAsync(EchoLines(20_000, toStderr: false), CancellationToken.None);

        result.TimedOut.Should().BeFalse("超出上限的部分必须继续读出丢弃，否则子进程会被背压卡住");
        result.ExitCode.Should().Be(0);
        result.StandardOutput.Length.Should().Be(64 * 1024, "结果按 64 KiB 截断，不能把整段输出读进内存");
    }

    [Fact(DisplayName = "超时判定：超过软超时仍必须树杀并标记 TimedOut")]
    public async Task RunAsync_ExceedingSoftTimeout_IsKilledAndFlagged()
    {
        var service = new CommandExecutionService(new CommandExecutionOptions { SoftTimeoutSeconds = 1 });

        // 持续输出且永不自行结束（只用 shell 内建，不依赖 ping/sleep 等外部命令是否在 PATH 上）。
        // 目的：验证"读流与等待并行"的改动没有破坏超时→树杀链路。
        var request = OperatingSystem.IsWindows()
            ? new CommandRequest { FileName = "cmd.exe", Arguments = ["/c", "for /L %i in (1,1,2147483647) do @echo x"] }
            : new CommandRequest { FileName = "/bin/sh", Arguments = ["-c", "while :; do echo x; done"] };

        var result = await service.RunAsync(request, CancellationToken.None);

        result.TimedOut.Should().BeTrue();
        // 被强杀的进程退出码由操作系统决定（Windows 常见 1 / 0xC000013A），
        // 实现如实回传实际退出码，故此处不断言具体值。
        result.ExitCode.Should().NotBe(0, "被树杀的进程不应报告成功退出");
    }

    // 构造"输出 N 行固定载荷"的请求（跨平台：Windows 用 cmd，Unix 用 sh）。
    private static CommandRequest EchoLines(int lines, bool toStderr)
    {
        var redirect = toStderr ? " 1>&2" : string.Empty;
        return OperatingSystem.IsWindows()
            ? new CommandRequest
            {
                FileName = "cmd.exe",
                Arguments = ["/c", $"for /L %i in (1,1,{lines}) do @echo {Payload}{redirect}"],
            }
            : new CommandRequest
            {
                FileName = "/bin/sh",
                Arguments = ["-c", $"i=0; while [ $i -lt {lines} ]; do echo {Payload}{redirect}; i=$((i+1)); done"],
            };
    }
}
