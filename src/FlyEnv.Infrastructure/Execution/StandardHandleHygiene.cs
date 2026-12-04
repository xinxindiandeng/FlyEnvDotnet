using System.Runtime.InteropServices;

namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 标准句柄继承性治理（仅 Windows）。
///
/// 背景（2026-12-03 实测）：.NET 的 <c>Process.Start</c> 一旦启用重定向，就以
/// <c>bInheritHandles = TRUE</c> 创建子进程，于是父进程**所有可继承句柄**都会被子进程继承——
/// 包括调用方（bash / CI / 任何管道）接给本进程的 stdout。后果是守护型服务启动后仍握着管道写端：
/// <c>flyenv service start nginx | grep …</c> 在 flyenv 退出后依然收不到 EOF，整条管道永久挂起。
/// 实测对照：把 stdout 换成文件（非管道）则立刻返回；换成未安装的版本（不 spawn 子进程）也立刻返回——
/// 说明挂起来自被拉起的子进程，而非 CLI 自身未退出。
///
/// 处置：宿主启动时把本进程的三个标准句柄标记为**不可继承**。子进程的 stdout/stderr 由
/// <see cref="CommandExecutionService.SpawnTreeAsync"/> 重定向新建管道提供，本就不依赖继承，
/// 因此这一步只切断泄漏，不改变任何合法行为。
/// </summary>
public static partial class StandardHandleHygiene
{
    private const int StdInputHandle = -10;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint HandleFlagInherit = 0x1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetHandleInformation(nint hObject, uint dwMask, uint dwFlags);

    /// <summary>
    /// 把本进程的 stdin/stdout/stderr 句柄标记为不可继承（非 Windows 平台为空操作）。
    /// 幂等；在拉起任何子进程之前调用一次即可。
    /// </summary>
    public static void MakeStandardHandlesNonInheritable()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // 失败不抛：句柄不可继承是"更干净"而非"正确性"前提，拿不到就退回原有行为
        // （管道挂起这个缺陷仍在，但不该让宿主因此起不来）。
        foreach (var which in new[] { StdInputHandle, StdOutputHandle, StdErrorHandle })
        {
            var handle = GetStdHandle(which);
            if (handle == 0 || handle == -1)
                continue;
            _ = SetHandleInformation(handle, HandleFlagInherit, 0);
        }
    }
}
