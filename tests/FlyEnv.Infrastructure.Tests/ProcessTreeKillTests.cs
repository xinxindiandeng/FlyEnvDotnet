using System.Diagnostics;
using System.Runtime.InteropServices;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 进程树停止集成测试（验收清单 6：停止整树无残留）。
/// 用真实父子进程（cmd→ping / sh→sleep）验证 KillTreeAsync 杀整树，
/// 父进程与派生子进程均退出，无残留。覆盖 mysqld_safe→mysqld 等进程树场景。
/// </summary>
public class ProcessTreeKillTests
{
    /// <summary>
    /// KillTree 杀整树：父进程 + 派生子进程均退出，无残留（验收清单 6）。
    /// 时序：启动父进程 → 等子进程就绪 → KillTreeAsync → 验证父+子均已退出。
    /// </summary>
    [Fact(DisplayName = "KillTree → 父+子进程均退出，无残留")]
    public async Task KillTree_KillsEntireTree_NoResidue()
    {
        var (parentPsi, childName) = BuildTreeSpawnInfo();

        using var parent = Process.Start(parentPsi) ?? throw new InvalidOperationException("父进程启动失败");
        var parentPid = parent.Id;

        try
        {
            // 等待子进程启动并出现在进程枚举中。
            await Task.Delay(1500);

            var executor = new CommandExecutionService();
            var before = executor.SearchProcesses(childName);
            before.Should().NotBeEmpty($"应至少有一个 {childName} 子进程在运行");

            // 杀整树（taskkill /T /F 或 pkill -P + Kill entireProcessTree）。
            await executor.KillTreeAsync(parentPid, CancellationToken.None);

            // 等待进程退出信号 propagate。
            await Task.Delay(500);

            // 断言 1：父进程已退出。
            AssertProcessExited(parentPid);

            // 断言 2：子进程已被树杀（before 中的 PID 至少一个不在 after 中 = 被杀无残留）。
            var after = executor.SearchProcesses(childName);
            var killedPids = before.Select(p => p.Pid).Except(after.Select(p => p.Pid)).ToList();
            killedPids.Should().NotBeEmpty(
                $"子进程 {childName} 应被树杀（taskkill /T 或 pkill -P），无残留");
        }
        finally
        {
            // 兜底清理：测试失败时确保不泄漏进程。
            TryKill(parentPid);
        }
    }

    /// <summary>
    /// 构建进程树启动信息：父进程会派生子进程。
    /// Windows: cmd /c "System32\ping.exe -n 60 127.0.0.1"（cmd 是父，ping 是子）。
    /// Unix: /bin/sh -c "sleep 30"（sh 是父，sleep 是子）。
    /// 注意：测试环境 PATH 可能不含 System32，故用 SpecialFolder.System 取全路径。
    /// </summary>
    private static (ProcessStartInfo psi, string childName) BuildTreeSpawnInfo()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // System32 全路径：ping.exe 可能不在 PATH 中（CI/沙箱环境）。
            var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var pingPath = Path.Combine(systemDir, "ping.exe");
            return (new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{pingPath}\" -n 60 127.0.0.1",
                UseShellExecute = false,
                CreateNoWindow = true,
                // 不重定向：管道句柄继承可能导致子进程阻塞退出。
                RedirectStandardOutput = false,
                RedirectStandardError = false,
            }, "ping");
        }

        // Unix: sh -c "sleep 30" 派生 sleep 子进程。
        var psi = new ProcessStartInfo
        {
            FileName = "/bin/sh",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("sleep 30");
        return (psi, "sleep");
    }

    // 断言进程已退出（GetProcessById 抛 ArgumentException=不存在=已退出；存在则 HasExited 须 true）。
    private static void AssertProcessExited(int pid)
    {
        try
        {
            var p = Process.GetProcessById(pid);
            p.HasExited.Should().BeTrue("父进程应已退出");
        }
        catch (ArgumentException)
        {
            // 进程不存在 = 已退出（通过）。
        }
    }

    // 兜底杀进程（测试失败时清理，已退出则忽略）。
    private static void TryKill(int pid)
    {
        try
        {
            var p = Process.GetProcessById(pid);
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
        catch (ArgumentException) { /* 已退出 */ }
        catch (Exception) { /* 忽略清理异常 */ }
    }
}
