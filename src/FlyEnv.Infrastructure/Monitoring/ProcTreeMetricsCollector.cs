using System.Collections.Concurrent;
using System.Diagnostics;
using FlyEnv.Core.Monitoring;

namespace FlyEnv.Infrastructure.Monitoring;

/// <summary>
/// 进程资源记账采集器（开发文档 I6 / C4）。
/// 跨平台经 .NET Process API 记账：RSS=WorkingSet64、句柄=HandleCount、
/// CPU%=TotalProcessorTime 差分 ÷ 墙钟差分 ÷ 核数 ×100（实例保存上次基线）。
/// ponytail: v1 记账根进程；整树聚合需 ParentPid 枚举（Win=WMI/快照、Unix=/proc 递归），
/// 升级路径：A12 处置链接入时以进程树快照扩展 CollectTreeAsync。瞬时退出进程不记账（可接受）。
/// </summary>
public sealed class ProcTreeMetricsCollector
{
    // 上次采样基线（pid → (墙钟, 累计CPU)），CPU% 差分用。
    private readonly ConcurrentDictionary<int, (DateTimeOffset At, TimeSpan Cpu)> _lastBaseline = new();

    /// <summary>
    /// 采集进程（树根）资源指标。进程不存在/已退出 → 返回 null（调用方视服务已停）。
    /// </summary>
    /// <param name="rootPid">根 PID。</param>
    /// <param name="ct">取消令牌。</param>
    public Task<ServiceMetrics?> CollectTreeAsync(int rootPid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            using var proc = Process.GetProcessById(rootPid);
            if (proc.HasExited)
            {
                _lastBaseline.TryRemove(rootPid, out _);
                return Task.FromResult<ServiceMetrics?>(null);
            }

            proc.Refresh(); // 刷新缓存计数器（WorkingSet/Handle/CpuTime）。

            var now = DateTimeOffset.UtcNow;
            var cpu = proc.TotalProcessorTime;
            var cpuPercent = 0.0;

            // 差分 CPU%：首采无基线为 0；基线间隔过短防除零。
            if (_lastBaseline.TryGetValue(rootPid, out var last))
            {
                var wall = (now - last.At).TotalSeconds;
                var delta = (cpu - last.Cpu).TotalSeconds;
                if (wall > 0.1)
                    cpuPercent = Math.Clamp(delta / wall / Environment.ProcessorCount * 100.0, 0, 100.0 * Environment.ProcessorCount);
            }

            _lastBaseline[rootPid] = (now, cpu);

            return Task.FromResult<ServiceMetrics?>(new ServiceMetrics
            {
                RssBytes = proc.WorkingSet64,
                CpuPercent = Math.Round(cpuPercent, 2),
                Handles = proc.HandleCount,
                SampledAt = now,
            });
        }
        catch (ArgumentException)
        {
            // PID 不存在：清理基线并按已停处理。
            _lastBaseline.TryRemove(rootPid, out _);
            return Task.FromResult<ServiceMetrics?>(null);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 受保护进程（OpenProcess 拒绝访问）：进程存活但计数器不可读 → 零值样本，存活判定不受影响。
            return Task.FromResult<ServiceMetrics?>(new ServiceMetrics { SampledAt = DateTimeOffset.UtcNow });
        }
    }
}
