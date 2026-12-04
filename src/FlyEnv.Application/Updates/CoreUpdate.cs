using System.Globalization;
using FlyEnv.Application.Logging;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;

namespace FlyEnv.Application.Updates;

/// <summary>
/// 更新编排 L4 实现（A8 / P5 步骤 3，partial 见 UpdateOrchestrator.cs）。
/// 核心更新 = 原子替换旧核心（.bak 回滚点）→ 标记重启待定（H1 秒级重开）。
/// 核心洞察（架构 §20）：托管服务是独立 OS 进程，核心重启天然无损；
/// 重启后 RuntimeReconciler 对账即恢复（A11，P4 已落地并测试）。
/// </summary>
public sealed partial class UpdateOrchestrator
{
    // 重启待定标记文件（core 目录下；H1 启动时读取决定是否秒级重开）。
    private string RestartPendingFile => _paths.Resolve("core/restart-pending.txt");

    /// <summary>当前是否已标记核心重启待定（H1/UI 查询）。</summary>
    public bool RestartPending => File.Exists(RestartPendingFile);

    /// <summary>待重开的核心版本（无待定=null）。</summary>
    public string? PendingVersion
        => RestartPending ? File.ReadAllText(RestartPendingFile).Trim() : null;

    /// <summary>
    /// H1 启动消费 restart-pending（P7 步骤 5）：核心替换已在 ApplyL4 原子完成，
    /// 此处读待重开版本 → 清标记 → 返回版本供宿主沿用/重开；无待定返回 null（no-op）。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>待重开的核心版本；无待定=null。</returns>
    public async Task<string?> ConsumeRestartPendingAsync(CancellationToken ct)
    {
        var pending = RestartPendingFile;
        if (!File.Exists(pending))
            return null;

        var version = (await File.ReadAllTextAsync(pending, ct).ConfigureAwait(false)).Trim();
        File.Delete(pending);
        await _audit.RecordAsync(new AuditEvent
        {
            Category = AuditCategory.Update,
            Action = "ConsumeRestartPending",
            Module = "core",
            Detail = string.Format(CultureInfo.CurrentCulture, "restart pending consumed, running v{0}", version),
        }, CancellationToken.None).ConfigureAwait(false);
        return version;
    }

    /// <inheritdoc />
    public async Task<OperationResult<CoreUpdateResult>> ApplyL4Async(CorePackage package, CancellationToken ct)
    {
        if (_core is null)
            return OperationResult<CoreUpdateResult>.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.update.notConfigured"),
                Message = ApplicationStrings.UpdateNotConfigured,
            });

        // 与 L0/L2/L3 互斥（验收 P5-6/7）：核心更新期间配置与其他更新冻结。
        await _rollingGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 灰度前置（验收 5）：未命中桶拒绝核心更新。
            if (EnsureInRollout("core") is { } notInRollout)
                return OperationResult<CoreUpdateResult>.Fail(notInRollout);

            var installed = await _core.InstallAsync(package, ct).ConfigureAwait(false);
            if (!installed.Succeeded)
            {
                await _audit.RecordAsync(new AuditEvent
                {
                    Category = AuditCategory.Update,
                    Action = "ApplyL4Failed",
                    Module = "core",
                    Detail = installed.Error?.Message ?? string.Empty,
                }, CancellationToken.None).ConfigureAwait(false);
                return installed.ToCoreResult();
            }

            // 标记重启待定（原子写；H1 读此决定重开）。
            var pending = RestartPendingFile;
            Directory.CreateDirectory(Path.GetDirectoryName(pending)!);
            await File.WriteAllTextAsync(pending, package.NewVersion, ct).ConfigureAwait(false);

            await _events.PublishAsync(new PackageEvent
            {
                Kind = PackageEventKinds.CoreReplaced,
                IdentityKey = "core@" + package.NewVersion,
                Message = "core replaced -> " + package.NewVersion,
                Version = NextVersion(),
            }, ct).ConfigureAwait(false);

            await _audit.RecordAsync(new AuditEvent
            {
                Category = AuditCategory.Update,
                Action = "ApplyL4",
                Module = "core",
                Detail = "staged core v" + package.NewVersion + ", restart pending",
            }, CancellationToken.None).ConfigureAwait(false);

            return OperationResult<CoreUpdateResult>.Ok(new CoreUpdateResult
            {
                NewVersion = package.NewVersion,
                RestartPending = true,
            });
        }
        finally
        {
            _rollingGate.Release();
        }
    }
}

// OperationResult<string> → OperationResult<CoreUpdateResult> 适配（保留原错误信封）。
internal static class CoreUpdateResultAdapter
{
    /// <summary>安装失败映射为 CoreUpdateResult 失败（保留错误码/文案）。</summary>
    public static OperationResult<CoreUpdateResult> ToCoreResult(this OperationResult<string> source)
        => source.Succeeded
            ? OperationResult<CoreUpdateResult>.Ok(new CoreUpdateResult { NewVersion = source.Value! })
            : OperationResult<CoreUpdateResult>.Fail(source.Error!);
}