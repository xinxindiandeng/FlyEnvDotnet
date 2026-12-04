using System.Globalization;
using System.Text.Json;
using FlyEnv.Application.Events;
using FlyEnv.Application.Json;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Orchestration;
using FlyEnv.Application.Snapshot;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.Localization;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Storage;

namespace FlyEnv.Application.Updates;

/// <summary>
/// 更新编排实现（A8 / P5 步骤 1）。
/// 决策：
/// 1) 热更键 = 前缀白名单命中（fail-closed：表外键一律需重启，宁保守不误生效）；
/// 2) 快照承载「当前生效配置」，config.json 承载「期望配置」（含未生效的 restart 键，
///    启动时装载回快照）——两态分离避免「未生效配置被读作已生效」；
/// 3) L1 目录级替换（staging + Directory.Move 同卷原子），保留单个 .bak 回滚点
///    （最近 2 版本包保留属 I7/L2L3 范畴）。
/// </summary>
public sealed partial class UpdateOrchestrator : IUpdateOrchestrator
{
    /// <summary>配置快照存储名（组合根启动时 Store 装载）。</summary>
    public const string ConfigStoreName = "config";

    /// <summary>
    /// 热更键前缀白名单（监控/看门狗/更新/UI 类配置运行时可变；
    /// 路径/IPC/宿主等结构性配置需重启）。表外键 fail-closed 落重启分支。
    /// </summary>
    public static readonly IReadOnlyList<string> HotReloadPrefixes = new[]
    {
        "ui.", "monitoring.", "watchdog.", "updates.",
    };

    private readonly ISnapshotCenter _snapshots;
    private readonly IEventBus _events;
    private readonly IAuditSink _audit;
    private readonly IPathConfiguration _paths;
    private readonly IAtomicStore _store;
    private readonly string _configPath;
    private ICoreUpdater? _core;
    private long _eventVersion;

    /// <summary>构造更新编排器。</summary>
    /// <param name="snapshots">快照中心（A4，须已/将注册 "config" 存储）。</param>
    /// <param name="events">事件总线（A5，ConfigChanged/AssetReplaced 广播）。</param>
    /// <param name="audit">审计（L0/L1 留痕，A9）。</param>
    /// <param name="paths">路径配置（config.json 与资产目录约定）。</param>
    /// <param name="store">原子文件存储（I10，配置持久化）。</param>
    /// <param name="hosts">宿主编排（L2 滚动替换；null=L2L3 不可用）。</param>
    /// <param name="lifecycle">生命周期协调（L3 服务级切换与自动回滚；null=同上）。</param>
    /// <param name="packages">包索引（L2L3 前置校验与回滚点修剪；null=同上）。</param>
    /// <param name="core">核心更新器（L4 原子替换；null=L4 不可用）。</param>
    public UpdateOrchestrator(
        ISnapshotCenter snapshots, IEventBus events, IAuditSink audit,
        IPathConfiguration paths, IAtomicStore store,
        IModuleHostOrchestrator? hosts = null, ILifecycleCoordinator? lifecycle = null,
        IPackageStore? packages = null, ICoreUpdater? core = null)
    {
        _snapshots = snapshots;
        _events = events;
        _audit = audit;
        _paths = paths;
        _store = store;
        _configPath = paths.Resolve("config.json");
        _hosts = hosts;
        _lifecycle = lifecycle;
        _packages = packages;
        _core = core;
    }

    /// <summary>
    /// 装载持久化期望配置进快照（组合根启动时调用）：
    /// config.json 含上次未生效的 restart 键，经此在本次进程内生效（验收 P5-1 后半闭环）。
    /// 缺失/损坏回退空配置（I10 不阻塞启动）。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    public async Task LoadPersistedAsync(CancellationToken ct)
    {
        var persisted = await _store.LoadJsonAsync<ConfigSnapshot>(_configPath, ct).ConfigureAwait(false)
            ?? new ConfigSnapshot();
        _snapshots.Store<ConfigSnapshot>(ConfigStoreName, persisted);
    }

    /// <inheritdoc />
    public async Task<OperationResult<L0Result>> ApplyL0Async(ConfigChangeSet changes, CancellationToken ct)
    {
        if (changes.IsEmpty)
            return OperationResult<L0Result>.Ok(new L0Result());

        // 与 L2/L3 滚动更新互斥（验收 P5-7）：draining/切换期间配置冻结（排队等待，不撕裂）。
        await _rollingGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ApplyL0CoreAsync(changes, ct).ConfigureAwait(false);
        }
        finally
        {
            _rollingGate.Release();
        }
    }

    // L0 主体（ApplyL0Async 持互斥闸后调用）。
    private async Task<OperationResult<L0Result>> ApplyL0CoreAsync(ConfigChangeSet changes, CancellationToken ct)
    {
        // 分流：热更键（进快照）与重启键（仅持久化）。
        var hotChanged = new Dictionary<string, string>();
        var restartKeys = new List<string>();
        foreach (var (key, value) in changes.Changed)
        {
            if (IsHotReloadable(key))
                hotChanged[key] = value;
            else
                restartKeys.Add(key);
        }
        var hotRemoved = new List<string>();
        foreach (var key in changes.Removed)
        {
            if (IsHotReloadable(key))
                hotRemoved.Add(key);
            else
                restartKeys.Add(key);
        }

        // 热更部分：读当前快照 → 合并 → CAS 发布 → 广播。
        if (hotChanged.Count > 0 || hotRemoved.Count > 0)
        {
            var current = _snapshots.Get<ConfigSnapshot>(ConfigStoreName);
            if (current is null)
                return OperationResult<L0Result>.Fail(new ErrorEnvelope
                {
                    Code = new ErrorCode("app.snapshot.notFound"),
                    Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.SnapshotStoreMissing, ConfigStoreName),
                    Details = new Dictionary<string, string> { ["name"] = ConfigStoreName },
                });

            var update = await _snapshots.UpdateAsync(
                ConfigStoreName, Merge(current, new ConfigChangeSet
                {
                    Changed = hotChanged,
                    Removed = hotRemoved,
                }), ct).ConfigureAwait(false);
            if (!update.Succeeded)
                return OperationResult<L0Result>.Fail(update.Error!); // CAS 冲突：调用方重试。

            await _events.PublishAsync(new ConfigChanged
            {
                Scope = ConfigStoreName,
                Version = NextVersion(),
            }, ct).ConfigureAwait(false);
        }

        // 持久化完整期望配置（当前生效 + 本次全部变更；restart 键重启后经装载生效）。
        var persisted = await _store.LoadJsonAsync<ConfigSnapshot>(_configPath, ct).ConfigureAwait(false)
            ?? new ConfigSnapshot();
        await _store.SaveJsonAsync(_configPath, Merge(persisted, changes), ct).ConfigureAwait(false);

        await _audit.RecordAsync(new AuditEvent
        {
            Category = AuditCategory.ConfigHotReload,
            Action = "ApplyL0",
            Detail = string.Format(CultureInfo.CurrentCulture, "applied {0}, restart-required {1}",
                hotChanged.Count + hotRemoved.Count, restartKeys.Count),
        }, CancellationToken.None).ConfigureAwait(false);

        var applied = hotChanged.Keys.Concat(hotRemoved).ToArray();
        return OperationResult<L0Result>.Ok(new L0Result
        {
            AppliedKeys = applied,
            RestartRequiredKeys = restartKeys,
        });
    }

    /// <summary>键是否热更（前缀白名单命中）。</summary>
    private static bool IsHotReloadable(string key)
        => HotReloadPrefixes.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>合并变更集到基线（增/改/删）。</summary>
    private static ConfigSnapshot Merge(ConfigSnapshot baseline, ConfigChangeSet changes)
    {
        var values = new Dictionary<string, string>(baseline.Values);
        foreach (var (key, value) in changes.Changed)
            values[key] = value;
        foreach (var key in changes.Removed)
            values.Remove(key);
        return new ConfigSnapshot { Values = values };
    }

    /// <summary>事件版本号（广播去重用，进程内单调）。</summary>
    private ulong NextVersion() => (ulong)Interlocked.Increment(ref _eventVersion);
}