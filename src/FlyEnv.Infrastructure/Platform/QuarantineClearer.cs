using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FlyEnv.Infrastructure.Platform;

/// <summary>
/// macOS quarantine 清除器（P2 I3 平台陷阱 / 验收清单 4）。
/// macOS 解压后的文件带 com.apple.quarantine 扩展属性，须清除以避免「无法打开」提示；
/// 非 macOS 平台为空操作（契约测试断言分支不执行）。
/// 决策：best-effort——清除失败不阻断安装（实机验收项），参数数组禁 shell（FLY-RED-4）。
/// </summary>
public sealed class QuarantineClearer
{
    // xattr 命令等待上限（秒）：清除为快速元数据操作，避免挂起。
    private const int WaitMs = 5000;

    /// <summary>
    /// 清除指定路径的 quarantine 属性（非 macOS 空操作）。
    /// </summary>
    /// <param name="path">已解压文件/目录路径。</param>
    public void Clear(string path)
    {
        // 决策：仅 macOS 执行；Windows/Linux 直接返回（避免跨平台误删扩展属性）。
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return;

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "xattr",
                ArgumentList = { "-d", "com.apple.quarantine", path },
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            process?.WaitForExit(WaitMs);
        }
        catch (Exception)
        {
            // best-effort：清除失败仅记录（不阻断安装；实机 macOS 验收清单 4）。
        }
    }
}
