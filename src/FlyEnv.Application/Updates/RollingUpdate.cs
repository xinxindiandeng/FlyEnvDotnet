using System.Globalization;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Orchestration;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Application.Updates;

/// <summary>
/// 更新编排 L2/L3 实现（A8+A10 / P5 步骤 2，partial 见 UpdateOrchestrator.cs）。
/// L2 扩展 = ModuleHost 宿主级滚动替换（复用 A10 ReplaceAsync：握手就绪→旧宿主 draining）；
/// L3 官方服务包 = 服务级版本切换（A3 SwitchVersionAsync + 失败自动回滚旧版）。
/// 决策：
/// 1) 与 L0 共享 _rollingGate 互斥闸——draining/切换期间配置冻结（排队不撕裂，验收 P5-7）；
/// 2) 前置校验 fail-closed：新版本未安装/协议不满足 → 不动旧实例（验收 P5-4）；
/// 3) 成功后修剪回滚点（保留当前运行版本 + 最近 2 个已安装版本，P5 §6 坑 3）。
/// </summary>
public sealed partial class UpdateOrchestrator
{
    // 回滚点保留数（当前运行版本之外另保留最近 N 个，I7）。
    private const int RollbackKeep = 2;

    /// <summary>L2 宿主编排（null=未装配，L2L3 返回 notConfigured）。</summary>
    private readonly IModuleHostOrchestrator? _hosts;

    /// <summary>L3 服务级切换编排（同上）。</summary>
    private readonly ILifecycleCoordinator? _lifecycle;

    /// <summary>包索引（前置校验 + 回滚点修剪）。</summary>
    private readonly IPackageStore? _packages;

    /// <summary>L0/L2L3 互斥闸：滚动替换期间配置冻结（验收 P5-7）。</summary>
    private readonly SemaphoreSlim _rollingGate = new(1, 1);

    /// <inheritdoc />
    public async Task<OperationResult> ApplyL2L3Async(UpdatePackage package, CancellationToken ct)
    {
        if (_hosts is null || _lifecycle is null || _packages is null)
            return UpdateFail("app.update.notConfigured", ApplicationStrings.UpdateNotConfigured);

        await _rollingGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 前置：灰度分桶（验收 5，未命中桶拒绝，不动旧实例）。
            if (EnsureInRollout(package.Flag.Name) is { } notInRollout)
                return OperationResult.Fail(notInRollout);

            // 前置：新版本须已安装（A16 下载+校验前置；fail-closed 不动旧实例）。
            var installed = await FindInstalledAsync(package.Flag, package.NewVersion, ct).ConfigureAwait(false);
            if (installed is null)
                return UpdateFail("app.update.packageNotInstalled", string.Format(
                    CultureInfo.CurrentCulture, ApplicationStrings.PackageNotInstalled,
                    package.Flag.Name, package.NewVersion));

            var result = package.IsServicePackage
                ? await SwitchServiceAsync(package, ct).ConfigureAwait(false)
                : await ReplaceHostAsync(package, ct).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                // 失败留痕（验收 P5-4「回滚点记录」）：旧实例已保留/已回滚，审计可追溯。
                await _audit.RecordAsync(new AuditEvent
                {
                    Category = AuditCategory.Update,
                    Action = "ApplyL2L3Failed",
                    Module = package.Flag.Name,
                    Detail = result.Error?.Message ?? string.Empty,
                }, CancellationToken.None).ConfigureAwait(false);
                return result;
            }

            // 成功：修剪回滚点（保留运行版本 + 最近 2 版）→ 广播 + 审计。
            var running = _lifecycle.GetRuntimeState(package.Flag)?.Version;
            await PruneRollbackPointsAsync(package.Flag, package.IsServicePackage ? running : null, ct).ConfigureAwait(false);
            await _events.PublishAsync(new PackageEvent
            {
                Kind = PackageEventKinds.Replaced,
                IdentityKey = installed.Identity.IdentityKey,
                Message = package.Flag.Name + "@" + package.NewVersion,
                Version = NextVersion(),
            }, ct).ConfigureAwait(false);
            await _audit.RecordAsync(new AuditEvent
            {
                Category = AuditCategory.Update,
                Action = "ApplyL2L3",
                Module = package.Flag.Name,
                Detail = "upgraded to " + package.NewVersion,
            }, CancellationToken.None).ConfigureAwait(false);
            return OperationResult.Ok();
        }
        finally
        {
            _rollingGate.Release();
        }
    }

    // L3 服务级：切换 + 失败自动回滚（旧版本未运行则拉回，验收 P5-4）。
    private async Task<OperationResult> SwitchServiceAsync(UpdatePackage package, CancellationToken ct)
    {
        var oldVersion = _lifecycle!.GetRuntimeState(package.Flag)?.Version;
        var switched = await _lifecycle.SwitchVersionAsync(
            package.Flag, package.NewVersion, OperationSource.System, ct).ConfigureAwait(false);
        if (switched.Succeeded)
            return switched;

        // 切换失败且服务停摆 → 自动回滚拉起旧版本（非运行旧版本跳过=本就未运行）。
        if (oldVersion is { } previous && _lifecycle.GetRuntimeState(package.Flag) is null)
        {
            var rollback = await _lifecycle.StartAsync(
                package.Flag, previous, OperationSource.System, CancellationToken.None).ConfigureAwait(false);
            await _audit.RecordAsync(new AuditEvent
            {
                Category = AuditCategory.Update,
                Action = "AutoRollback",
                Module = package.Flag.Name,
                Detail = string.Format(CultureInfo.CurrentCulture, "rollback to {0}: {1}",
                    previous, rollback.Succeeded ? "ok" : "failed"),
            }, CancellationToken.None).ConfigureAwait(false);
        }
        return switched;
    }

    // L2 宿主级：滚动替换当前活动宿主（单宿主拓扑取首个；多宿主升级为按清单定向）。
    private async Task<OperationResult> ReplaceHostAsync(UpdatePackage package, CancellationToken ct)
    {
        var current = _hosts!.ActiveHosts().FirstOrDefault();
        if (current is null)
            return UpdateFail("app.update.noActiveHost", ApplicationStrings.NoActiveHost);

        var replaced = await _hosts.ReplaceAsync(
            current, package.ManifestPath, package.Token, package.RequiresProtocol, ct).ConfigureAwait(false);
        return replaced.Succeeded
            ? OperationResult.Ok()
            : OperationResult.Fail(replaced.Error!);
    }

    // 回滚点修剪：已安装版本降序保留运行版本 + 最近 N 个，其余删目录 + 摘索引。
    private async Task PruneRollbackPointsAsync(ModuleFlag flag, string? runningVersion, CancellationToken ct)
    {
        var installed = (await _packages!.ListAsync(flag, ct).ConfigureAwait(false))
            .Where(e => e.State == PackageState.Installed)
            .OrderByDescending(e => e.Identity.Version, VersionFallbackComparer.Instance)
            .ToList();

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(runningVersion))
            keep.Add(runningVersion);
        foreach (var entry in installed.Take(RollbackKeep))
            keep.Add(entry.Identity.Version);

        foreach (var entry in installed)
        {
            if (keep.Contains(entry.Identity.Version))
                continue;
            // ponytail: 删除失败静默（目录被占用等）；残留条目下轮修剪重试，不影响更新结果。
            try { if (Directory.Exists(entry.ExtractDir)) Directory.Delete(entry.ExtractDir, recursive: true); }
            catch (Exception) { /* 目录删除失败：索引仍移除，磁盘残留待手动清 */ }
            try { await _packages.RemoveAsync(entry.Identity, ct).ConfigureAwait(false); }
            catch (Exception) { /* 索引移除失败：下轮修剪重试 */ }
        }
    }

    // 查询模块指定版本的已安装条目（null=未安装）。
    private async Task<PackageIndexEntry?> FindInstalledAsync(ModuleFlag flag, string version, CancellationToken ct)
    {
        var entries = await _packages!.ListAsync(flag, ct).ConfigureAwait(false);
        return entries.FirstOrDefault(e =>
            e.State == PackageState.Installed
            && string.Equals(e.Identity.Version, version, StringComparison.OrdinalIgnoreCase));
    }

    // 构造更新失败信封。
    private static OperationResult UpdateFail(string code, string message) => OperationResult.Fail(new ErrorEnvelope
    {
        Code = new ErrorCode(code),
        Message = message,
    });
}

/// <summary>
/// 版本字符串比较器（回滚点排序用）：优先语义版本（"1.10" &gt; "1.9"），
/// 解析失败降级序数字符串比较（时间戳式版本等场景）。
/// </summary>
internal sealed class VersionFallbackComparer : IComparer<string>
{
    public static readonly VersionFallbackComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        var xValid = Version.TryParse(x, out var vx);
        var yValid = Version.TryParse(y, out var vy);
        return (xValid, yValid) switch
        {
            (true, true) => vx!.CompareTo(vy!), // TryParse(NotNullWhen) 流分析跨元组模式不传播，显式断言。
            (true, false) => 1,   // 语义版本排前（回滚点倾向保留规范版本号）。
            (false, true) => -1,
            _ => string.CompareOrdinal(x, y),
        };
    }
}
