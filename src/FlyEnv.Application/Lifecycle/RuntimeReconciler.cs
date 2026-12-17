using System.Collections.Concurrent;
using System.Diagnostics;
using FlyEnv.Application.Events;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Network;
using Serilog;

namespace FlyEnv.Application.Lifecycle;

/// <summary>
/// 启动对账器（A11 / P4 结转端口告警）。扫描持久化 PID 文件：
/// 进程存活 → 恢复运行态（Adopted，本会话未启动但进程在跑）；
/// 进程已死 → 清理孤儿 PID 文件；清理时若声明端口仍被监听 → 广播 ServiceAlerted
/// （疑似端口被抢；PortKill 处置见 A12 策略矩阵，P4 步骤 3 接入）。
/// </summary>
public sealed class RuntimeReconciler
{
    private readonly IEventBus _events;
    private readonly IRuntimeStore _store;
    private readonly ILogger _logger;

    // 事件版本号（独立于协调器；消费方按 (事件类型, Version) 去重）。
    private long _eventVersion;

    /// <summary>构造对账器（依赖构造注入）。</summary>
    public RuntimeReconciler(IEventBus events, IRuntimeStore store, ILogger logger)
    {
        _events = events;
        _store = store;
        _logger = logger;
    }

    /// <summary>
    /// 执行对账：恢复存活运行态 / 清理孤儿文件 / 端口被抢告警。
    /// </summary>
    /// <param name="runtime">协调器运行态登记表（恢复的条目写入此处）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>恢复/清理统计。</returns>
    public async Task<RuntimeReconcileResult> ReconcileAsync(
        ConcurrentDictionary<ModuleFlag, ServiceRuntimeEntry> runtime, CancellationToken ct)
    {
        var entries = await _store.LoadAllAsync(ct).ConfigureAwait(false);
        var adopted = 0;
        var cleaned = 0;

        foreach (var entry in entries)
        {
            if (IsProcessAlive(entry.Pid))
            {
                // 进程存活 → 恢复运行态（Adopted 语义）。
                // **但 Paused 必须原样保留**：被挂起的进程照样存活，把它改写成 Adopted
                // 会让下一次 `service resume` 认为「没暂停过」而直接失败，用户只能重启服务
                // （2026-12-12 实测：pause 后另起一个 CLI 进程 resume → notPaused）。
                runtime[entry.Flag] = entry with
                {
                    State = entry.State == ServiceRunState.Paused
                        ? ServiceRunState.Paused
                        : ServiceRunState.Adopted,
                };
                adopted++;
                _logger.Information("对账恢复运行态：{Flag} v{Version} pid={Pid} state={State}",
                    entry.Flag.Name, entry.Version, entry.Pid, entry.State);
            }
            else
            {
                // 进程已死 → 清理孤儿 PID 文件。
                await _store.RemoveAsync(entry.Flag, ct).ConfigureAwait(false);
                cleaned++;
                _logger.Information("对账清理孤儿 PID 文件：{Flag} pid={Pid}", entry.Flag.Name, entry.Pid);

                // 端口被抢检测（P4 验收 11 告警部分）：进程已死但声明端口仍被监听。
                if (entry.Ports.Count > 0 && PortProbe.AnyInUse(entry.Ports))
                {
                    await PublishAlertAsync(entry.Flag).ConfigureAwait(false);
                    _logger.Warning("对账疑似端口被抢：{Flag} ports=[{Ports}]",
                        entry.Flag.Name, string.Join(",", entry.Ports));
                }
            }
        }

        return new RuntimeReconcileResult { Adopted = adopted, Cleaned = cleaned };
    }

    // 广播端口告警（A12 告警路由接入前先落事件总线，消费方自订阅）。
    private async Task PublishAlertAsync(ModuleFlag flag)
    {
        var version = (ulong)System.Threading.Interlocked.Increment(ref _eventVersion);
        await _events.PublishAsync(new ServiceAlerted
        {
            Flag = flag,
            AlertKey = "portHeld",
            Severity = HealthStatus.Critical,
            Version = version,
        }, CancellationToken.None).ConfigureAwait(false);
    }

    // 检查进程是否存活（跨平台）。PID 不存在则 GetProcessById 抛 ArgumentException。
    private static bool IsProcessAlive(int pid)
    {
        try
        {
            // 对 pid=0（未初始化）或负数视为不存活。
            if (pid <= 0)
                return false;
            // using：Process 持有进程句柄，不释放会在每次对账时泄漏一个（句柄耗尽后
            // 连正常的进程枚举都会失败）。
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
    }
}
