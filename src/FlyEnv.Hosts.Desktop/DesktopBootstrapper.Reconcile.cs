using System.Collections.Concurrent;
using System.Globalization;
using System.Threading;
using FlyEnv.Application;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Application.Ipc;
using FlyEnv.Application.Json;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Monitoring;
using FlyEnv.Application.Orchestration;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Registry;
using FlyEnv.Application.Sites;
using FlyEnv.Application.Snapshot;
using FlyEnv.Application.Updates;
using FlyEnv.Application.Watchdog;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Monitoring;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Sites;
using FlyEnv.Infrastructure.Storage;
using FlyEnv.Ipc.Protocol;
using FlyEnv.Modules.Contributions;
using FlyEnv.Modules.Generated;
using Serilog;

namespace FlyEnv.Hosts.Desktop;

/// <summary>
/// 桌面宿主组合根——对账分部（A11）：会话心跳流的挂接、周期性孤儿清扫与
/// 宿主内存阈值检查；模块日志文件定位（LogSurgeMonitor 数据面）。
/// </summary>
public sealed partial class DesktopBootstrapper
{
    // 对账循环：映射新会话→注册心跳流；周期性清扫心跳超时残留（验收清单 5/6）。
    private async Task ReconcileLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            foreach (var sid in _router.SessionIds)
                if (_heartbeatStreams.TryAdd(sid, true))
                    _ = _registry.RunTrackedAsync(c => ConsumeHeartbeatAsync(sid, c), "hb-" + sid, ct);

            try
            {
                await _orchestrator.CleanupOrphansAsync(ct).ConfigureAwait(false);
                // 宿主内存超限检查（P4 结转 #5）：超限 → 优雅排空重启（冷却防风暴）。
                await _orchestrator.EnforceMemoryLimitsAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { /* 忽略单次清扫异常 */ }

            await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }
    }

    // 消费某会话的心跳流：**只是把它读空**——不读的话通道会积压/丢弃，
    // 且 StreamSlot 的生命周期挂在读循环上。心跳时间戳的记账在 ModuleHostOrchestrator
    // （HostState.LastHeartbeat），这里不再维护副本：早先那份按会话标识的记录既没人读，
    // 又只增不减（宿主每次重启都是一条新会话）。
    private async Task ConsumeHeartbeatAsync(string sessionId, CancellationToken ct)
    {
        try
        {
            await foreach (var _ in _router.StreamAsync<Heartbeat>(sessionId, MessageKind.Heartbeat, ct).ConfigureAwait(false))
            {
                // 丢弃内容：本类只关心"流是活的"。
            }
        }
        catch (OperationCanceledException) { /* 正常关停 */ }
    }

    // 模块日志文件定位（LogSurgeMonitor 数据面）：{logs}/{module}/ 最新 .log；无目录=null。
    private string? ResolveModuleLogFile(FlyEnv.Core.ModuleContracts.ModuleFlag flag)
    {
        var dir = Path.Combine(_paths.LogsDir, flag.Name);
        return Directory.Exists(dir)
            ? new DirectoryInfo(dir).EnumerateFiles("*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName
            : null;
    }
}
