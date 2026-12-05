using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 跨平台进程挂起/恢复实现（暂停服务）。
///
/// 平台差异与取舍：
/// ① <b>Windows</b>：用 ntdll 的 <c>NtSuspendProcess</c>/<c>NtResumeProcess</c>。
///    它们虽是「未文档化」API，但自 NT4 起稳定存在，Process Explorer / Sysinternals 同样依赖；
///    Win32 的公开替代（Thread.Suspend）只能挂单个线程，对多线程进程等于没挂——
///    挂起 nginx master 却放任 worker 继续跑，是最典型的「看起来暂停了其实还在服务」。
///    注意 NtResumeProcess 会把挂起计数减 1，反复 Suspend 两次要 Resume 两次才真的恢复；
///    本类**只允许一次有效挂起**（由协调器保证：已 Paused 再 Pause 直接拒绝），因此不暴露计数。
/// ② <b>Unix</b>：<c>kill(pid, SIGSTOP/SIGCONT)</c>。信号编号在 Linux 与 macOS 上不同
///    （SIGSTOP: Linux 19 / macOS 17；SIGCONT: Linux 18 / macOS 19），所以按平台取号，
///    不写死一个数字——写死必在其中一边失效，而失效表现是「暂停成功了但进程还在跑」。
/// </summary>
public sealed partial class ProcessSuspender : IProcessSuspender
{
    // ---- Windows ----
    private const uint ProcessSuspendResume = 0x0800;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [LibraryImport("ntdll.dll")]
    private static partial int NtSuspendProcess(nint processHandle);

    [LibraryImport("ntdll.dll")]
    private static partial int NtResumeProcess(nint processHandle);

    // ---- Unix ----
    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int SysKill(int pid, int sig);

    // Linux: SIGSTOP=19 SIGCONT=18；macOS: SIGSTOP=17 SIGCONT=19（数字不同，必须分别取）。
    private static int StopSignal => OperatingSystem.IsMacOS() ? 17 : 19;
    private static int ContSignal => OperatingSystem.IsMacOS() ? 19 : 18;

    /// <inheritdoc />
    public SuspensionResult Suspend(int pid) => Apply(pid, suspend: true);

    /// <inheritdoc />
    public SuspensionResult Resume(int pid) => Apply(pid, suspend: false);

    private static SuspensionResult Apply(int pid, bool suspend)
    {
        if (pid <= 0)
            return SuspensionResult.Fail($"非法 PID：{pid}");

        return OperatingSystem.IsWindows()
            ? ApplyWindows(pid, suspend)
            : ApplyUnix(pid, suspend);
    }

    private static SuspensionResult ApplyWindows(int pid, bool suspend)
    {
        var handle = OpenProcess(ProcessSuspendResume, false, pid);
        if (handle == 0)
            return SuspensionResult.Fail(new Win32Exception(Marshal.GetLastWin32Error()).Message);

        try
        {
            var status = suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle);
            // NTSTATUS：0 = STATUS_SUCCESS；非 0 按失败上报（不再猜具体含义，把码给出来便于排查）。
            return status == 0
                ? SuspensionResult.Ok()
                : SuspensionResult.Fail($"NTSTATUS 0x{status:X8}");
        }
        finally { _ = CloseHandle(handle); }
    }

    private static SuspensionResult ApplyUnix(int pid, bool suspend)
    {
        var rc = SysKill(pid, suspend ? StopSignal : ContSignal);
        if (rc == 0)
            return SuspensionResult.Ok();
        return SuspensionResult.Fail(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }
}
