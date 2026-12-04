using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using FlyEnv.Core.Errors;

namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 进程树辅助：跨平台实现进程树杀死与检索（I1 / 架构 §12 孤儿治理）。
/// I 层允许平台探测（RuntimeInformation）；业务层须经 IPlatformInfo 而非散落 OperatingSystem.IsXxx。
/// 注：完整 Job Object / PDEATHSIG 隔离在 S-2 Spike 中经 CsWin32 源生成落地（AOT 友好）。
/// </summary>
internal static class ProcessTreeHelper
{
    /// <summary>
    /// 杀死进程树（含子孙）。
    /// </summary>
    /// <param name="pid">根 PID。</param>
    /// <param name="ct">取消令牌。</param>
    public static async Task KillTreeAsync(int pid, CancellationToken ct)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                // 决策：taskkill /T 递归杀树，/F 强制；参数数组形式，禁 shell 拼接。
                using var killer = Process.Start(new ProcessStartInfo
                {
                    FileName = "taskkill",
                    ArgumentList = { "/PID", pid.ToString(), "/T", "/F" },
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                });
                if (killer is not null)
                    await killer.WaitForExitAsync(ct).ConfigureAwait(false);
                return;
            }

            // Linux / macOS：先杀子孙（pkill -P），再杀根；pgid 方式更彻底但需进程已入组。
            using var child = Process.Start(new ProcessStartInfo
            {
                FileName = "pkill",
                ArgumentList = { "-TERM", "-P", pid.ToString() },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            });
            if (child is not null)
                await child.WaitForExitAsync(ct).ConfigureAwait(false);

            try
            {
                using var root = Process.GetProcessById(pid);
                if (!root.HasExited)
                    root.Kill(entireProcessTree: true);
            }
            catch (ArgumentException)
            {
                // 根已退出，忽略。
            }
            catch (Exception ex)
            {
                throw new InfrastructureException(new ErrorEnvelope
                {
                    Code = new ErrorCode("infra.process.killFailed"),
                    Message = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.KillTreeFailed, pid),
                    Details = new Dictionary<string, string> { ["pid"] = pid.ToString() },
                }, ex);
            }
        }
        catch (InfrastructureException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new InfrastructureException(new ErrorEnvelope
            {
                Code = new ErrorCode("infra.process.killFailed"),
                Message = string.Format(CultureInfo.CurrentCulture, InfrastructureStrings.KillTreeException, pid),
                Details = new Dictionary<string, string> { ["pid"] = pid.ToString() },
            }, ex);
        }
    }

    /// <summary>
    /// 检索进程（按名称包含过滤）。
    /// </summary>
    /// <param name="nameFilter">名称过滤（空=全部）。</param>
    /// <returns>进程列表。</returns>
    public static IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter)
    {
        var list = new List<ProcessInfo>();
        var filter = string.IsNullOrWhiteSpace(nameFilter) ? null : nameFilter;
        foreach (var p in Process.GetProcesses())
        {
            // 每个 Process 对象都持有一个 OS 句柄：不释放会在反复调用时堆积到 GC 才回收。
            using var process = p;
            try
            {
                if (filter is not null && !process.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                list.Add(new ProcessInfo { Pid = process.Id, Name = process.ProcessName });
            }
            catch
            {
                // 进程可能在迭代期间退出；跳过。
            }
        }

        return list;
    }
}
