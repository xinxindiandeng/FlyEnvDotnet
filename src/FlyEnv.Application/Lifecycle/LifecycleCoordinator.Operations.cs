using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.PlatformProfiles;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using Serilog;

namespace FlyEnv.Application.Lifecycle;

/// <summary>
/// 生命周期协调器——停止/收尸/查询/崩溃/对账分部（A3）。
/// 停止走 graceful StopCommand（10s 超时）→ KillTree 回退；退出监视按 pid 精确收尸；
/// 对账委托 RuntimeReconciler（共享运行态登记表）。启动编排见主文件。
/// </summary>
public sealed partial class LifecycleCoordinator
{
    /// <inheritdoc />
    public async Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
    {
        using var releaser = await _gate.AcquireAsync(ServiceKey(flag), ct).ConfigureAwait(false);

        if (!_runtime.TryGetValue(flag, out var runtime))
            return Fail("app.service.notRunning", ApplicationStrings.ServiceNotRunning, flag.Name);

        _activeOps[flag] = new OperationSnapshot
        {
            Flag = flag, Kind = ServiceOperationKind.Stop, Source = source,
            StartedAt = DateTimeOffset.UtcNow,
        };
        try
        {
            // 解析平台节以获取 StopCommand（graceful 精确停止）；档案缺失时 section=null 回退 KillTree。
            PlatformSection? section = null;
            var profile = _profiles.TryResolve(flag);
            if (profile is not null)
                section = _resolver.Resolve(profile, _platform, out _);
            return await StopCoreAsync(flag, runtime, section, ct).ConfigureAwait(false);
        }
        finally
        {
            _activeOps.TryRemove(flag, out _);
        }
    }

    // 停止核心：graceful + StopCommand → admin command（超时回退 KillTree）；否则直接 KillTree。
    // 进程是否真退出：graceful 成功后按 _stopExitWindow 等它退（见下），超窗口/命令失败则树杀兜底。
    private async Task<OperationResult> StopCoreAsync(
        ModuleFlag flag, ServiceRuntimeEntry runtime, PlatformSection? section, CancellationToken ct)
    {
        // 0. 挂起中的进程收不到 graceful 信号——它根本不在调度里，信号只会排在队列上等它醒。
        //    不先恢复就去发停止命令，结果是白等满 10s 超时才回退树杀（用户看到「停止中」卡十秒）。
        //    这里先恢复调度，让 graceful 路径正常工作；恢复失败不致命（后面还有树杀兜底）。
        if (runtime.State == ServiceRunState.Paused && _suspender is not null)
        {
            var resumed = _suspender.Resume(runtime.Pid);
            if (!resumed.Succeeded)
                _logger.Warning("停止前恢复挂起进程失败 {Flag} pid={Pid}: {Error}（继续走树杀）",
                    flag.Name, runtime.Pid, resumed.Error);
        }

        // 1. 尝试 graceful 精确停止（StopMode=graceful 且声明了 StopCommand）。
        if (section is not null
            && string.Equals(section.StopMode, "graceful", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(section.StopCommand))
        {
            var stopCmd = section.StopCommand!.Replace("{root}", runtime.InstallPath, StringComparison.OrdinalIgnoreCase);
            // 停止参数同样要渲染 {root}：MySQL 的 stopArguments 是
            // "--defaults-file={root}/my.ini shutdown"，不渲染会把字面量交给 mysqladmin → 退出码 1，
            // 白白回退成树杀（2026-12-03 实测）。
            var stopArgs = ServiceBinPath.RenderArguments(runtime.InstallPath, section.StopArguments);
            try
            {
                // 停止命令给 10s 超时；超时或失败回退 KillTree（防服务 hung 住无法 graceful）。
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
                var result = await _executor.RunAsync(new CommandRequest
                {
                    FileName = stopCmd,
                    Arguments = stopArgs,
                    WorkingDirectory = runtime.InstallPath,
                }, timeoutCts.Token).ConfigureAwait(false);

                if (result.ExitCode == 0)
                {
                    // admin 命令返回 0 只代表「信号已送达」。nginx -s quit 是异步的：master 收到信号后
                    // 还要关监听、等 worker 收尾。这里必须等它真退，否则：
                    // ① 紧接着的 Start 让新进程写好 logs/nginx.pid，老 master 退出时**无条件 unlink**
                    //    该文件 → 下次 `nginx -s quit` 找不到 pid 文件、退出码 1（2026-12-04 实测）；
                    // ② 老进程还占着监听端口时新进程起不来（只在 error.log 留一行）。
                    // 窗口内没退 → 落到下面的树杀兜底（graceful 已尽力，不能无限等）。
                    if (_stopExitWindow <= TimeSpan.Zero || await WaitForProcessExitAsync(runtime.Pid, ct).ConfigureAwait(false))
                    {
                        await RemoveRuntimeAsync(flag, ct).ConfigureAwait(false);
                        await PublishStateAsync(flag, ServiceRunState.Stopped).ConfigureAwait(false);
                        _logger.Information("服务已优雅停止 {Flag} pid={Pid}", flag.Name, runtime.Pid);
                        return OperationResult.Ok();
                    }
                    _logger.Warning("graceful 停止已送达但进程 {Window}s 内未退出，回退树杀 {Flag}",
                        _stopExitWindow.TotalSeconds, flag.Name);
                }
                else if (!_executor.IsProcessAlive(runtime.Pid))
                {
                    // 命令非 0 但目标进程已经不在（典型：pid 文件先被删/进程先一步退出，
                    // admin 命令报「找不到 pid 文件」）→ 事实就是已停止，不必对着空号树杀。
                    await RemoveRuntimeAsync(flag, ct).ConfigureAwait(false);
                    await PublishStateAsync(flag, ServiceRunState.Stopped).ConfigureAwait(false);
                    _logger.Information("服务已停止 {Flag} pid={Pid}（graceful 返回 {Code}，进程已不在）",
                        flag.Name, runtime.Pid, result.ExitCode);
                    return OperationResult.Ok();
                }
                else
                {
                    // admin command 返回非 0 → 回退 KillTree。
                    _logger.Warning("graceful 停止返回 {Code}，回退树杀 {Flag}", result.ExitCode, flag.Name);
                }
            }
            catch (OperationCanceledException) { /* 超时 → 回退 KillTree */ }
            catch (Exception ex) { _logger.Warning(ex, "graceful 停止异常，回退树杀 {Flag}", flag.Name); }
        }

        // 2. 回退：KillTree 树杀 PID。
        try
        {
            await _executor.KillTreeAsync(runtime.Pid, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 决策：树杀失败仍移除登记（进程可能已退出），上报失败但不阻塞状态机。
            await RemoveRuntimeAsync(flag, ct).ConfigureAwait(false);
            await PublishStateAsync(flag, ServiceRunState.Crashed).ConfigureAwait(false);
            _logger.Error(ex, "停止失败 {Flag} pid={Pid}", flag.Name, runtime.Pid);
            return Fail("app.service.stopFailed", ApplicationStrings.ServiceStopFailed, flag.Name, ex.Message);
        }

        await RemoveRuntimeAsync(flag, ct).ConfigureAwait(false);
        await PublishStateAsync(flag, ServiceRunState.Stopped).ConfigureAwait(false);
        _logger.Information("服务已停止 {Flag} pid={Pid}", flag.Name, runtime.Pid);
        return OperationResult.Ok();
    }

    // 有界等待进程真退出：true=已退出（或已确认不在），false=窗口到点仍存活。
    // 决策：用 WaitForExitAsync 而不是轮询 IsProcessAlive——退出是即时事件，轮询要么漏、要么白等。
    private async Task<bool> WaitForProcessExitAsync(int pid, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_stopExitWindow);
        try
        {
            await _executor.WaitForExitAsync(pid, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 窗口到点（不是调用方取消）→ 复查一次存活，仍活则交回上层树杀。
            return !_executor.IsProcessAlive(pid);
        }
        catch (Exception ex)
        {
            // 监视异常（pid 不存在等）按「已退出」处理：进程不在就是目标状态。
            _logger.Debug(ex, "等待进程退出异常 pid={Pid}（按已退出处理）", pid);
            return true;
        }
    }

    // 移除运行态登记 + 删 PID 文件（A11 持久化清理，停止三处统一调用）。
    private async Task RemoveRuntimeAsync(ModuleFlag flag, CancellationToken ct)
    {
        _runtime.TryRemove(flag, out _);
        await _runtimeStore.RemoveAsync(flag, ct).ConfigureAwait(false);
    }

    // 进程退出监视（单服务轻量任务，挂起至进程退出或登记被移除）。
    // TryRemove(KeyValuePair) 按 pid 精确移除：避免旧服务退出晚到误删新登记的同类条目。
    private async Task MonitorExitAsync(ModuleFlag flag, int pid)
    {
        try
        {
            await _executor.WaitForExitAsync(pid, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // 监视被放弃（当前不传取消源，防御保留）。
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "服务退出监视异常 {Flag} pid={Pid}（忽略）", flag.Name, pid);
            return;
        }

        // 用户主动停止期间进程退出属**预期**：graceful 就是让进程自己退，树杀就是把它杀掉。
        // 这里只让位、不发布任何状态——终态由停止路径统一广播 Stopped。
        // 否则会出现「先 Crashed、后 Stopped」的错序（2026-12-04 实测 nginx）：UI 闪一下崩溃态，
        // 任何按 Crashed 触发处置的消费方（看门狗/对账）都会把主动停止误判成异常退出。
        if (_activeOps.TryGetValue(flag, out var op) && op.Kind == ServiceOperationKind.Stop)
        {
            _logger.Debug("进程退出发生在停止流程中 {Flag} pid={Pid}，按预期退出处理（不广播 Crashed）", flag.Name, pid);
            return;
        }

        var current = _runtime.TryGetValue(flag, out var entry) ? entry : null;
        if (current is null || current.Pid != pid)
            return; // 登记已被手动停止移除 / 已被新启动替换（pid 不匹配）：不动作。
        if (!_runtime.TryRemove(new KeyValuePair<ModuleFlag, ServiceRuntimeEntry>(flag, current)))
            return; // 竞态：停止路径已先移除。

        try { await _runtimeStore.RemoveAsync(flag, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _logger.Warning(ex, "退出收尸删 PID 文件失败 {Flag}", flag.Name); }
        await PublishStateAsync(flag, ServiceRunState.Crashed).ConfigureAwait(false);
        _logger.Warning("服务进程退出（崩溃/自然终止）{Flag} v{Version} pid={Pid}，已收尸并广播 Crashed",
            flag.Name, current.Version, pid);
    }

    /// <inheritdoc />
    public bool IsBusy(ModuleFlag flag) => _activeOps.ContainsKey(flag);

    /// <inheritdoc />
    public IReadOnlyList<OperationSnapshot> ActiveOperations() => _activeOps.Values.ToArray();

    /// <inheritdoc />
    public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag)
        => _runtime.TryGetValue(flag, out var entry) ? entry : null;

    /// <inheritdoc />
    public IReadOnlyList<ServiceRuntimeEntry> RunningServices() => _runtime.Values.ToArray();

    /// <inheritdoc />
    public async Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct)
    {
        // 单飞 gate：与启停操作串行化，防「标记崩溃撞上手动重启」（A3 仲裁）。
        using var releaser = await _gate.AcquireAsync(ServiceKey(flag), ct).ConfigureAwait(false);
        if (!_runtime.TryRemove(flag, out _))
            return; // 已无登记（手动停止先行）：无迁移。

        await _runtimeStore.RemoveAsync(flag, ct).ConfigureAwait(false);
        await PublishStateAsync(flag, ServiceRunState.Crashed).ConfigureAwait(false);
        _logger.Information("标记崩溃终态 {Flag}（看门狗放弃重启）", flag.Name);
    }

    /// <inheritdoc />
    public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct)
        // A11 启动对账（P4 结转：端口被抢告警）委托对账器，共享 _runtime 登记表。
        => _reconciler.ReconcileAsync(_runtime, ct);
}
