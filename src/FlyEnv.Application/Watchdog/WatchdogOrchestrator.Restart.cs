using System.Globalization;
using FlyEnv.Application.Logging;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Monitoring;
using Serilog;

namespace FlyEnv.Application.Watchdog;

/// <summary>
/// 看门狗处置面：重启排程/执行、放弃恢复、内存阈值扫描与判定小工具。
/// 告警矩阵分发见 <c>WatchdogOrchestrator.cs</c>。
/// </summary>
public sealed partial class WatchdogOrchestrator
{
    // ---- 重启排程与执行 ----

    // 排程：窗口剪枝 → 超预算放弃 → 指数退避定到期（第 n 次延迟=基准×2^n）。
    private async Task ScheduleRestartAsync(ModuleFlag flag, string version, WatchdogPolicy policy)
    {
        var st = _states.GetOrAdd(flag, _ => new FlagState());
        int executed;
        lock (st)
        {
            PruneWindow(st, policy.RestartWindow);
            executed = st.Restarts.Count;
            if (executed < policy.MaxRestarts)
            {
                // 退避指数上限 2^20 防溢出（窗口剪枝已保证 executed 通常个位数）。
                var factor = 1L << Math.Min(executed, 20);
                st.PendingRestartAt = DateTimeOffset.UtcNow
                    + TimeSpan.FromTicks(policy.RestartBackoff.Ticks * factor);
                st.PendingVersion = version;
            }
        }

        if (executed >= policy.MaxRestarts)
        {
            await GiveUpAsync(flag, policy).ConfigureAwait(false);
            return;
        }
        _logger.Information("看门狗排程重启 {Flag}（已执行 {Executed}/{Max}）", flag.Name, executed, policy.MaxRestarts);
    }

    // 放弃重启（验收 2「连续 4 次→failed」）：标记崩溃终态 + 通知 + 审计。
    private async Task GiveUpAsync(ModuleFlag flag, WatchdogPolicy policy)
    {
        if (_states.TryGetValue(flag, out var st))
            lock (st) { st.PendingRestartAt = null; }

        await _lifecycle.MarkCrashedAsync(flag, CancellationToken.None).ConfigureAwait(false);
        if (policy.Notify)
            await AlertAsync(flag, "watchdog.gaveUp", HealthStatus.Critical,
                string.Format(CultureInfo.CurrentCulture, "窗口内重启达上限 {0} 次，放弃自动恢复", policy.MaxRestarts)).ConfigureAwait(false);
        await AuditAsync(flag, "WatchdogGaveUp", "restart budget exhausted").ConfigureAwait(false);
        _logger.Error("看门狗放弃 {Flag}：窗口内重启达上限 {Max}", flag.Name, policy.MaxRestarts);
    }

    // 执行重启：磁盘预检 → Stop（容忍失败，崩溃场景 PID 可能已死）→ Start，全程经 A3 仲裁。
    private async Task ExecuteRestartAsync(ModuleFlag flag, FlagState st, CancellationToken ct)
    {
        string version;
        lock (st)
        {
            version = st.PendingVersion;
            st.PendingRestartAt = null;
            st.Restarts.Enqueue(DateTimeOffset.UtcNow);
        }

        var entry = _lifecycle.GetRuntimeState(flag);
        if (entry is null)
            return; // 到期前被手动停止：放弃（竞态由状态订阅清 pending，此处兜底）。

        // 磁盘不足预检拦截（矩阵：磁盘不足→不重启+告警）。读取失败放行（fail-open，防误拦）。
        var installRoot = string.IsNullOrEmpty(entry.InstallPath) ? AppContext.BaseDirectory : entry.InstallPath;
        var free = _freeDiskBytes is not null ? _freeDiskBytes(installRoot) : QueryFreeDisk(installRoot);
        if (free < MinFreeDiskBytes)
        {
            await AlertAsync(flag, "disk.insufficient", HealthStatus.Critical,
                string.Format(CultureInfo.CurrentCulture, "剩余 {0:F0}MB 低于阈值，拦截自动重启", free / 1024.0 / 1024)).ConfigureAwait(false);
            await AuditAsync(flag, "WatchdogDiskBlocked", "insufficient disk space").ConfigureAwait(false);
            return;
        }

        // 处置必走 A3（service:{flag} 单飞；与手动操作天然串行化）。
        await _lifecycle.StopAsync(flag, OperationSource.Watchdog, ct).ConfigureAwait(false);
        var start = await _lifecycle.StartAsync(flag, version, OperationSource.Watchdog, ct).ConfigureAwait(false);
        await AuditAsync(flag, "WatchdogRestart",
            string.Format(CultureInfo.CurrentCulture, "restart {0}: {1}", version, start.Succeeded ? "ok" : start.Error?.Message)).ConfigureAwait(false);
        _logger.Information("看门狗重启 {Flag} → {Outcome}", flag.Name, start.Succeeded ? "ok" : start.Error?.Message);
    }

    // ---- 内存阈值（验收 5 告警部分；ModuleHost 超限 draining 属宿主层，不在服务看门狗域） ----

    // 扫描运行服务最新采样：超限边沿告警；可配重启（同样进退避预算）。
    private async Task ScanMemoryAsync(CancellationToken ct)
    {
        foreach (var entry in _lifecycle.RunningServices())
        {
            var policy = _policy(entry.Flag);
            if (policy.MemoryLimitMB <= 0)
                continue;

            // 最近 1 分钟采样（A7 L1 每 5s 入环，取最新即可）。
            var last = _ring.Slice(entry.Flag, TimeSpan.FromMinutes(1)).LastOrDefault();
            if (last is null)
                continue;

            var limitBytes = (long)policy.MemoryLimitMB * 1024 * 1024;
            var over = last.Metrics.RssBytes > limitBytes;
            var st = _states.GetOrAdd(entry.Flag, _ => new FlagState());
            bool edge;
            lock (st)
            {
                edge = st.MemoryAlerted != over;
                st.MemoryAlerted = over;
            }
            if (!edge || !over)
                continue; // 无边沿或已恢复：不重复告警。

            await AlertAsync(entry.Flag, "memory.limit", HealthStatus.Degraded,
                string.Format(CultureInfo.CurrentCulture, "rss={0:F0}MB 超限 {1}MB",
                    last.Metrics.RssBytes / 1024.0 / 1024, policy.MemoryLimitMB)).ConfigureAwait(false);
            if (policy.RestartOnMemoryLimit)
                await ScheduleRestartAsync(entry.Flag, entry.Version, policy).ConfigureAwait(false);
        }
    }

    // ---- 小工具 ----

    // 窗口剪枝：弹出滑出计数窗口的重启时间戳。
    private static void PruneWindow(FlagState st, TimeSpan window)
    {
        var cutoff = DateTimeOffset.UtcNow - window;
        while (st.Restarts.Count > 0 && st.Restarts.Peek() < cutoff)
            st.Restarts.Dequeue();
    }

    // 进程存活判定（PID 复用窗口极小，与对账器同款取舍）。
    private static bool IsProcessAlive(int pid)
    {
        try
        {
            if (pid <= 0)
                return false;
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    // 磁盘剩余空间（路径根解析；异常放行 long.MaxValue 防 DriveInfo 不可用误拦）。
    private static long QueryFreeDisk(string path)
    {
        try
        {
            var root = System.IO.Path.GetFullPath(path);
            return new System.IO.DriveInfo(System.IO.Path.GetPathRoot(root)!).AvailableFreeSpace;
        }
        catch (Exception)
        {
            return long.MaxValue;
        }
    }
}
