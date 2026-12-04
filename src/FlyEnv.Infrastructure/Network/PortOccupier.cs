using System.Diagnostics;
using System.Globalization;

namespace FlyEnv.Infrastructure.Network;

/// <summary>
/// 端口占用者识别与处置（开发文档 A12 PortKill 联动 / P4 验收 4）。
/// 平台命令快照识别 LISTEN 进程 PID：Win=netstat -ano，Unix=lsof -t；
/// 识别失败（命令缺失/权限不足）返回 null，调用方降级为仅告警（fail-safe 不误杀）。
/// ponytail: 每次调用起一个 netstat/lsof 进程（秒级快照），量小可接受；
/// 升级路径：GetActiveTcpListeners + IPHLPAPI owner PID 单快照 API。
/// </summary>
public static class PortOccupier
{
    /// <summary>
    /// 识别端口的监听进程 PID（无占用/无法识别 → null）。
    /// </summary>
    /// <param name="port">端口号。</param>
    /// <returns>占用者 PID；null=端口空闲或平台命令不可用。</returns>
    public static async Task<int?> FindPidAsync(int port, CancellationToken ct)
    {
        try
        {
            var output = await RunCaptureAsync(
                OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("netstat", "-ano -p tcp") { RedirectStandardOutput = true }
                    : new ProcessStartInfo("lsof", $"-nP -t -iTCP:{port} -sTCP:LISTEN") { RedirectStandardOutput = true },
                ct).ConfigureAwait(false);
            if (output is null)
                return null;

            if (OperatingSystem.IsWindows())
                return ParseNetstat(output, port);
            // lsof -t：每行一个裸 PID，有输出即占用者。
            return int.TryParse(output.Trim(), CultureInfo.InvariantCulture, out var pid) ? pid : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null; // 命令不存在等：降级为未知占用者。
        }
    }

    /// <summary>
    /// 杀掉占用进程树（PortKill，策略 KillPortOccupier 显式开启才可到达）。
    /// 特权进程杀失败由调用方捕获降级（不升级 Helper 提权，防误杀边界）。
    /// </summary>
    /// <param name="pid">占用者 PID。</param>
    public static void Kill(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 进程已退出/权限不足：占用者可能自行释放，静默（告警已含 PID 供人工处置）。
        }
    }

    // 运行平台命令并捕获 stdout（失败/超时 3s → null）。
    private static async Task<string?> RunCaptureAsync(ProcessStartInfo info, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var proc = Process.Start(info);
        if (proc is null)
            return null;

        var output = await proc.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
        try { await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return null; } // 超时：快照不可信。
        return output;
    }

    // 解析 netstat -ano：过滤 LISTENING 行，本地地址端口匹配 → 行尾 PID。
    private static int? ParseNetstat(string output, int port)
    {
        var suffix = ":" + port.ToString(CultureInfo.InvariantCulture);
        foreach (var line in output.Split('\n'))
        {
            var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // TCP  local:port  foreign  LISTENING  pid（状态列在倒二，PID 在行尾）。
            if (cols.Length >= 5 && cols[3] == "LISTENING"
                && cols[1].EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(cols[4], CultureInfo.InvariantCulture, out var pid))
                return pid;
        }
        return null;
    }
}
