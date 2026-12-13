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
    /// 找出指定父进程下**映像名匹配**的直接子进程（仅 Windows；未找到返回 0）。
    /// 用途：入口被 cmd 包装时（日志重定向）真正对外服务的是 cmd 的子进程，
    /// 而暂停/存活监视/收尸都必须作用在服务进程上——挂住 cmd 等于什么都没挂。
    /// 只认名字匹配的子进程：cmd 会先拉 conhost、批处理还会跑 findstr 之类的临时工具，
    /// 随便取第一个会把 pid 指到短命进程上（存活自检随即误判「启动后立即退出」）。
    /// </summary>
    /// <param name="parentPid">父进程 PID。</param>
    /// <param name="exeName">期望的映像名（不含扩展名，忽略大小写）。</param>
    /// <returns>子进程 PID；未找到返回 0。</returns>
    public static int FindChildPid(int parentPid, string exeName)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || parentPid <= 0 || string.IsNullOrEmpty(exeName))
            return 0;

        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == InvalidHandleValue)
            return 0;

        try
        {
            var entry = new ProcessEntry32W { Size = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (!Process32First(snapshot, ref entry))
                return 0;

            do
            {
                if (entry.ParentProcessId == (uint)parentPid
                    && entry.ProcessId != (uint)parentPid
                    && string.Equals(Path.GetFileNameWithoutExtension(entry.ExeFile), exeName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return (int)entry.ProcessId;
                }
            }
            while (Process32Next(snapshot, ref entry));

            return 0;
        }
        finally
        {
            _ = CloseHandle(snapshot);
        }
    }

    // ---- Toolhelp32 快照（父/子关系只能从这里读，.NET 未暴露 Parent）----
    private const uint Th32csSnapProcess = 0x00000002;
    private static readonly nint InvalidHandleValue = -1;

    // 注：PROCESSENTRY32W 含内联字符数组，只能走传统 DllImport 编组（LibraryImport 不接受非 blittable）。
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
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
