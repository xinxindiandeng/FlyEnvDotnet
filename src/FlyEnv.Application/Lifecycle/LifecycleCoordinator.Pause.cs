using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Infrastructure.Execution;
using Serilog;

namespace FlyEnv.Application.Lifecycle;

/// <summary>
/// 生命周期协调器——暂停/恢复分部（A3 扩展）。
///
/// 为什么暂停要单独做，而不是「停止 + 稍后启动」：
/// ① 停止会释放端口，重启要重新加载配置、重建连接池、重连数据库；对调试场景（改一行配置想试一下）
///    代价太高，且会丢掉进程内的热状态（opcache、连接、session）。
/// ② 暂停只挂起调度，进程原封不动。恢复后从原处继续——这才是用户说「先暂停一下」时想要的行为。
///
/// 因此状态必须如实区分：Paused ≠ Stopped。暂停期间端口仍被占用，若 UI 显示「已停止」，
/// 用户会去点启动，然后撞端口失败——这类「状态撒谎」比功能缺失更难排查。
/// </summary>
public sealed partial class LifecycleCoordinator
{
    // 进程挂起实现（null=未接入：Pause/Resume 明确失败，而不是静默假装成功）。
    // 决策：不给默认实现——单元测试里 pid 是桩值，若默认走真实系统调用，
    // 可能把宿主自己的进程挂起（灾难性副作用），宁可显式失败。
    private readonly IProcessSuspender? _suspender;

    // 暂停/恢复的通知通道（与安装完成同一套 IUserNotifier；null=不发通知）。
    private readonly IUserNotifier? _notifier;

    /// <inheritdoc />
    public async Task<OperationResult> PauseAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
    {
        using var releaser = await _gate.AcquireAsync(ServiceKey(flag), ct).ConfigureAwait(false);

        if (!_runtime.TryGetValue(flag, out var runtime))
            return Fail("app.service.notRunning", ApplicationStrings.ServiceNotRunning, flag.Name);

        // 幂等边界：已暂停再暂停直接拒绝。理由不是洁癖——Windows 的 NtSuspendProcess 有挂起计数，
        // 重复挂起两次就要恢复两次才真的恢复，于是「恢复」按钮点一次看着没反应（实际计数还剩 1）。
        if (runtime.State == ServiceRunState.Paused)
            return Fail("app.service.alreadyPaused", ApplicationStrings.ServiceAlreadyPaused, flag.Name);

        if (_suspender is null)
            return Fail("app.service.pauseFailed", ApplicationStrings.ServicePauseFailed,
                flag.Name, "未接入进程挂起实现（IProcessSuspender）");

        _activeOps[flag] = new OperationSnapshot
        {
            Flag = flag, Kind = ServiceOperationKind.Pause, Source = source,
            StartedAt = DateTimeOffset.UtcNow, Version = runtime.Version,
        };
        try
        {
            var result = _suspender.Suspend(runtime.Pid);
            if (!result.Succeeded)
            {
                _logger.Warning("暂停失败 {Flag} pid={Pid}: {Error}", flag.Name, runtime.Pid, result.Error);
                return Fail("app.service.pauseFailed", ApplicationStrings.ServicePauseFailed,
                    flag.Name, result.Error ?? string.Empty);
            }

            // 事实登记：进程还在，只是不再被调度。PID/端口/启动时间全部保留。
            var paused = runtime with { State = ServiceRunState.Paused };
            _runtime[flag] = paused;
            await _runtimeStore.SaveAsync(paused, ct).ConfigureAwait(false);
            await PublishStateAsync(flag, ServiceRunState.Paused).ConfigureAwait(false);

            _logger.Information("服务已暂停 {Flag} pid={Pid}（进程仍在，端口未释放）", flag.Name, runtime.Pid);
            await NotifyAsync(NotificationLevel.Warning, ApplicationStrings.NotifyServicePaused,
                flag, runtime.Pid, ct).ConfigureAwait(false);
            return OperationResult.Ok();
        }
        finally
        {
            _activeOps.TryRemove(flag, out _);
        }
    }

    /// <inheritdoc />
    public async Task<OperationResult> ResumeAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
    {
        using var releaser = await _gate.AcquireAsync(ServiceKey(flag), ct).ConfigureAwait(false);

        if (!_runtime.TryGetValue(flag, out var runtime))
            return Fail("app.service.notRunning", ApplicationStrings.ServiceNotRunning, flag.Name);

        // 未暂停就恢复：对正常运行的服务发 SIGCONT 是无意义信号，且会把状态错改成 Running。
        if (runtime.State != ServiceRunState.Paused)
            return Fail("app.service.notPaused", ApplicationStrings.ServiceNotPaused, flag.Name);

        if (_suspender is null)
            return Fail("app.service.resumeFailed", ApplicationStrings.ServiceResumeFailed,
                flag.Name, "未接入进程挂起实现（IProcessSuspender）");

        _activeOps[flag] = new OperationSnapshot
        {
            Flag = flag, Kind = ServiceOperationKind.Resume, Source = source,
            StartedAt = DateTimeOffset.UtcNow, Version = runtime.Version,
        };
        try
        {
            var result = _suspender.Resume(runtime.Pid);
            if (!result.Succeeded)
            {
                _logger.Warning("恢复失败 {Flag} pid={Pid}: {Error}", flag.Name, runtime.Pid, result.Error);
                return Fail("app.service.resumeFailed", ApplicationStrings.ServiceResumeFailed,
                    flag.Name, result.Error ?? string.Empty);
            }

            var resumed = runtime with { State = ServiceRunState.Running };
            _runtime[flag] = resumed;
            await _runtimeStore.SaveAsync(resumed, ct).ConfigureAwait(false);
            await PublishStateAsync(flag, ServiceRunState.Running).ConfigureAwait(false);

            _logger.Information("服务已恢复 {Flag} pid={Pid}", flag.Name, runtime.Pid);
            await NotifyAsync(NotificationLevel.Info, ApplicationStrings.NotifyServiceResumed,
                flag, runtime.Pid, ct).ConfigureAwait(false);
            return OperationResult.Ok();
        }
        finally
        {
            _activeOps.TryRemove(flag, out _);
        }
    }

    // 发通知（未注入通道时静默跳过；失败只记日志，不影响已达成的事实）。
    private async Task NotifyAsync(NotificationLevel level, string format, ModuleFlag flag, int pid, CancellationToken ct)
    {
        if (_notifier is null)
            return;
        try
        {
            await _notifier.NotifyAsync(new UserNotification
            {
                Level = level,
                Title = level == NotificationLevel.Warning
                    ? ApplicationStrings.NotifyTitleServicePaused
                    : ApplicationStrings.NotifyTitleServiceResumed,
                Message = string.Format(CultureInfo.CurrentCulture, format, flag.Name, pid),
                Flag = flag,
                Key = $"svc.{level}:{flag.Name}:{pid}",
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warning(ex, "服务通知发送失败 {Flag}", flag.Name);
        }
    }
}
