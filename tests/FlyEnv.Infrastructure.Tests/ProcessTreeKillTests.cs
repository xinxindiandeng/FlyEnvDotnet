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
            var executor = new CommandExecutionService();

            // 等子进程真的出现——**不要**用固定 sleep。
            // 实测（run 48116413285 的 windows 腿）：`Task.Delay(1500)` 之后仍然枚举不到 ping，
            // 于是"应至少有一个 ping 子进程"在**杀之前**就失败了，把一条好用例变成偶发红。
            // 真正的不变量是"最终会出现"，而不是"1.5 秒后必须出现"。
            var appeared = await WaitUntilAsync(
                () => executor.SearchProcesses(childName).Count > 0, TimeSpan.FromSeconds(20));
            var beforePids = executor.SearchProcesses(childName).Select(p => p.Pid).ToList();
            appeared.Should().BeTrue(
                $"启动后 {childName} 子进程应在 20s 内出现（父进程 pid={parentPid}）");
            beforePids.Should().NotBeEmpty();

            // 杀整树（taskkill /T /F 或 pkill -P + Kill entireProcessTree）。
            await executor.KillTreeAsync(parentPid, CancellationToken.None);

            // 树杀是异步的：任务发出去到"枚举不到"之间还有几毫秒，固定 sleep 同样在赌调度。
            var cleared = await WaitUntilAsync(
                () => !IsProcessAlive(parentPid) && beforePids.TrueForAll(pid => !IsProcessAlive(pid)),
                TimeSpan.FromSeconds(20));

            var aliveChildren = beforePids.Where(IsProcessAlive).ToList();
            cleared.Should().BeTrue(
                $"父进程与 {childName} 子进程都应被树杀，无残留；" +
                $"父进程存活={IsProcessAlive(parentPid)}，仍存活的子进程=[{string.Join(",", aliveChildren)}]");
        }
        finally
        {
            // 兜底清理：测试失败时确保不泄漏进程。
            TryKill(parentPid);
        }
    }

    // 等"最终为真"的条件成立（带超时）。返回最后一次的判定值，便于断言时给出原因。
    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(100).ConfigureAwait(false);
        }
        return condition();
    }

    // 进程是否仍活着（不存在 = 已退出 = false）。
    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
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
