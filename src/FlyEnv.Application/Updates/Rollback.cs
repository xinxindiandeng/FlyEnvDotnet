using System.Globalization;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Snapshot;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Updates;

namespace FlyEnv.Application.Updates;

/// <summary>
/// 更新编排灰度 + 回滚实现（A8 / P5 步骤 4，partial 见 UpdateOrchestrator.cs）。
/// 灰度：update.rolloutPercentage 按机器哈希分桶，未命中桶拒绝更新（验收 5）；
/// 回滚：从回滚点（已安装高点版本，排除运行版本）切回旧版，失败保留现状（验收 4/9）。
/// </summary>
public sealed partial class UpdateOrchestrator
{
    /// <summary>灰度配置键（updates 前缀=热更可调，L0 直接生效）。</summary>
    private const string RolloutPercentageKey = "updates.rolloutPercentage";

    /// <inheritdoc />
    public async Task<OperationResult<string>> RollbackAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
    {
        if (_packages is null || _lifecycle is null)
            return OperationResult<string>.Fail(UpdateFail("app.update.notConfigured", ApplicationStrings.UpdateNotConfigured).Error!);

        await _rollingGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var running = _lifecycle.GetRuntimeState(flag)?.Version;
            var installed = (await _packages.ListAsync(flag, ct).ConfigureAwait(false))
                .Where(e => e.State == PackageState.Installed)
                .OrderByDescending(e => e.Identity.Version, VersionFallbackComparer.Instance)
                .ToList();

            // 回滚点 = 已安装且非当前运行的最高版本（最近一次升级的目标即最高）。
            var target = installed
                .FirstOrDefault(e => !string.Equals(e.Identity.Version, running, StringComparison.OrdinalIgnoreCase))
                ?.Identity.Version;
            if (target is null)
                return OperationResult<string>.Fail(UpdateFail("app.update.noRollbackPoint",
                    string.Format(CultureInfo.CurrentCulture, ApplicationStrings.NoRollbackPoint, flag.Name)).Error!);

            var switched = await _lifecycle.SwitchVersionAsync(flag, target, source, ct).ConfigureAwait(false);
            if (!switched.Succeeded)
            {
                await _audit.RecordAsync(new AuditEvent
                {
                    Category = AuditCategory.Update,
                    Action = "RollbackFailed",
                    Module = flag.Name,
                    Detail = switched.Error?.Message ?? string.Empty,
                }, CancellationToken.None).ConfigureAwait(false);
                return OperationResult<string>.Fail(switched.Error!);
            }

            await _audit.RecordAsync(new AuditEvent
            {
                Category = AuditCategory.Update,
                Action = "Rollback",
                Module = flag.Name,
                Detail = string.Format(CultureInfo.CurrentCulture, "rolled back to {0}", target),
            }, CancellationToken.None).ConfigureAwait(false);

            await _events.PublishAsync(new PackageEvent
            {
                Kind = PackageEventKinds.RolledBack,
                IdentityKey = flag.Name + "@" + target,
                Message = flag.Name + "@" + target + " (rollback)",
                Version = NextVersion(),
            }, ct).ConfigureAwait(false);

            return OperationResult<string>.Ok(target);
        }
        finally
        {
            _rollingGate.Release();
        }
    }

    /// <summary>
    /// 灰度前置检查（验收 5）：读 update.rolloutPercentage 配置，未命中桶拒绝更新。
    /// 未配置 / 100=全量 / 0=不发。机器哈希 StableHash(MachineId)%100 命中才放行。
    /// </summary>
    /// <param name="module">模块名（fail-closed 错误文案用）。</param>
    /// <returns>null=放行；非 null=灰度未命中拒绝。</returns>
    private ErrorEnvelope? EnsureInRollout(string module)
    {
        var snapshot = _snapshots.Get<ConfigSnapshot>(ConfigStoreName);
        if (snapshot is null
            || !snapshot.Values.TryGetValue(RolloutPercentageKey, out var raw)
            || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var percentage))
            return null; // 未配置灰度 = 全量发布。

        if (Rollout.InRollout(Rollout.MachineId(), percentage))
            return null;

        return UpdateFail("app.update.notInRollout", string.Format(
            CultureInfo.CurrentCulture, ApplicationStrings.NotInRollout,
            module, percentage)).Error;
    }
}