using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 批处理入口（<c>.bat</c>/<c>.cmd</c>）的执行回归测试。
/// </summary>
/// <remarks>
/// 为什么必须有这组用例：Windows 上 <c>.bat</c> 不是可执行映像，
/// <c>Process.Start</c> 直接起它会抛 <c>Win32Exception</c>（"不是有效的应用程序"）。
/// 而 tomcat / emqx / nacos 这些模块的入口就是批处理——不包一层 <c>cmd.exe</c>，
/// 它们在 Windows 上永远起不来，且报错看不出原因。
/// <para>
/// 这条路径只有真跑一次才知道通不通，所以用真的临时 <c>.bat</c> 文件验证，
/// 不用替身：要验的恰恰是"操作系统肯不肯执行它"。
/// </para>
/// <para>
/// 非 Windows 平台直接返回（<c>.bat</c> 在 Unix 上没有意义）。
/// 这是**跳过**而不是"用 sh 脚本替代"：换成 .sh 验的是另一条代码路径，证明不了这条。
/// </para>
/// </remarks>
public class CommandExecutionServiceBatchEntryTests
{
    [Fact(DisplayName = "批处理入口：RunAsync 能执行 .bat 并取回输出")]
    public async Task RunAsync_ExecutesBatchScript()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var token = "batch-" + Guid.NewGuid().ToString("N")[..8];
        var script = CreateScript($"@echo off\r\necho {token}\r\n");
        try
        {
            var service = new CommandExecutionService(new CommandExecutionOptions { SoftTimeoutSeconds = 30 });

            var result = await service.RunAsync(
                new CommandRequest { FileName = script }, CancellationToken.None);

            result.ExitCode.Should().Be(0, "批处理必须被执行；stderr：" + result.StandardError);
            result.StandardOutput.Should().Contain(
                token, "输出必须来自脚本本身 —— 拿不到输出说明 cmd 根本没跑到脚本");
        }
        finally
        {
            DeleteQuietly(script);
        }
    }

    [Fact(DisplayName = "批处理入口：SpawnTreeAsync 能拉起常驻 .bat 并可按树终止")]
    public async Task SpawnTreeAsync_StartsLongRunningBatchScript()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // 常驻脚本：批处理没有 sleep，用 timeout 循环；不加 >nul 会刷满 stdout 管道。
        var script = CreateScript("@echo off\r\n:loop\r\ntimeout /t 1 >nul\r\ngoto loop\r\n");
        var service = new CommandExecutionService(new CommandExecutionOptions { SoftTimeoutSeconds = 30 });
        var pid = 0;
        try
        {
            pid = await service.SpawnTreeAsync(
                new CommandRequest { FileName = script }, CancellationToken.None);

            pid.Should().BeGreaterThan(0, "拉起成功必须返回 PID");

            // 给 cmd 一点时间进入循环：立刻探测可能在脚本被解释之前就下结论。
            await Task.Delay(1000);
            service.IsProcessAlive(pid).Should().BeTrue(
                "常驻批处理必须仍在运行 —— 立即退出说明 cmd 包装的参数没传对");
        }
        finally
        {
            if (pid > 0)
                await service.KillTreeAsync(pid, CancellationToken.None);

            // 树杀之后必须真的没了：否则残留的 cmd 会占着句柄，后续用例受牵连。
            if (pid > 0)
            {
                await Task.Delay(500);
                service.IsProcessAlive(pid).Should().BeFalse("树杀之后进程必须消失");
            }

            DeleteQuietly(script);
        }
    }

    // 写到临时目录：脚本内容含随机串，避免并发用例互相覆盖。
    private static string CreateScript(string content)
    {
        var dir = Path.Combine(Path.GetTempPath(), "flyenv-bat-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "entry.bat");
        File.WriteAllText(path, content);
        return path;
    }

    private static void DeleteQuietly(string scriptPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(scriptPath);
            if (dir is not null && Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言结果。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }
}
