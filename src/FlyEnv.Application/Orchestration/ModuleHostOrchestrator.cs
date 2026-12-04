using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using FlyEnv.Application.Logging;
using FlyEnv.Core.Errors;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Ipc.Protocol;

namespace FlyEnv.Application.Orchestration;

/// <summary>
/// ModuleHost 编排实现（A1）。
/// 维护宿主表与心跳；超时触发回收（Job Object/PDEATHSIG 隔离在 S-2 Spike 落地）。
/// 决策：心跳超时先树杀残留，重建策略由调用方决定（验收清单 5）。
/// 契约见 <see cref="IModuleHostOrchestrator"/>，启动选项见 <see cref="ModuleHostOptions"/>。
/// </summary>
public sealed class ModuleHostOrchestrator : IModuleHostOrchestrator
{
    // 心跳超时阈值（超过即判定失联）。
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(15);
    // 排空等待的进程存活轮询间隔。
    private static readonly TimeSpan ExitPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>宿主登记：含引擎/清单/令牌（内存超限重建复用）与最近心跳。</summary>
    private sealed record HostState(
        string HostId, int Pid, string Engine, string ManifestPath, string Token,
        DateTimeOffset LastHeartbeat);

    private readonly ConcurrentDictionary<string, HostState> _hosts = new();
    // 排空中宿主（防心跳回调把已摘除宿主重新登记）。
    private readonly ConcurrentDictionary<string, bool> _draining = new();
    // 已就绪宿主（RegisterHeartbeat 首次登记=握手完成；A10 滚动替换就绪判定）。
    private readonly ConcurrentDictionary<string, bool> _ready = new();
    private readonly ICommandExecutor _executor;
    private readonly ModuleHostOptions _options;
    private readonly Func<int, CancellationToken, Task<long?>>? _rssReader;
    private readonly IAuditSink? _audit;
    // 上次超限重启时间（冷却防重启风暴）。
    private DateTimeOffset? _lastRestartAt;

    /// <summary>构造 ModuleHost 编排器。</summary>
    /// <param name="executor">命令执行器（I1）。</param>
    /// <param name="options">ModuleHost 启动选项。</param>
    /// <param name="rssReader">宿主 RSS 读取（pid → 字节；null=禁用内存检查；组合根绑 ProcTreeMetricsCollector）。</param>
    /// <param name="audit">审计（超限重启留痕，A9；null=不审计）。</param>
    public ModuleHostOrchestrator(
        ICommandExecutor executor, ModuleHostOptions? options = null,
        Func<int, CancellationToken, Task<long?>>? rssReader = null,
        IAuditSink? audit = null)
    {
        _executor = executor;
        _options = options ?? new ModuleHostOptions();
        _rssReader = rssReader;
        _audit = audit;
    }

    /// <inheritdoc />
    public async Task<OperationResult<string>> SpawnModuleHostAsync(string engine, string manifestPath, string token, CancellationToken ct)
    {
        var hostId = Guid.NewGuid().ToString("N");
        try
        {
            // 决策：拉起 ModuleHost（实际路径由组合根解析）；参数数组禁 shell；携带一次性令牌。
            var args = _options.ArgumentPrefix
                .Concat(new[] { "--engine", engine, "--manifest", manifestPath, "--token", token })
                .ToArray();
            var pid = await _executor.SpawnTreeAsync(new CommandRequest
            {
                FileName = _options.ExecutablePath,
                Arguments = args,
            }, ct).ConfigureAwait(false);
            _hosts[hostId] = new HostState(hostId, pid, engine, manifestPath, token, DateTimeOffset.UtcNow);
            return OperationResult<string>.Ok(hostId);
        }
        catch (InfrastructureException ex)
        {
            return OperationResult<string>.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.orchestrator.spawnFailed"),
                Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.ModuleHostSpawnFailed, ex.Message),
            });
        }
    }

    /// <inheritdoc />
    public void RegisterHeartbeat(string hostId, int pid)
    {
        if (_draining.ContainsKey(hostId))
            return; // 排空中：不回登记（心跳可能滞后于摘除决策）。
        _ready[hostId] = true; // 首条心跳=握手完成（A10 就绪判定）。
        if (_hosts.TryGetValue(hostId, out var state))
            _hosts[hostId] = state with { LastHeartbeat = DateTimeOffset.UtcNow };
        else
            _hosts[hostId] = new HostState(hostId, pid, string.Empty, string.Empty, string.Empty, DateTimeOffset.UtcNow);
    }

    /// <inheritdoc />
    public Task ForceKillTreeAsync(int pid, CancellationToken ct)
        => _executor.KillTreeAsync(pid, ct);

    /// <inheritdoc />
    /// <remarks>
    /// 优雅排空三段式（P4 结转 #5 / P5 步骤 0）：注册表摘除（心跳不再回登记）→
    /// 下发 drain 指令（宿主停接新任务、完成在途）→ 等进程退出至多 DrainingTimeout →
    /// 超时强杀树兜底。A10 滚动替换复用本流程。
    /// </remarks>
    public async Task DrainAsync(string hostId, CancellationToken ct)
    {
        if (!_hosts.TryRemove(hostId, out var state))
            return;
        _draining[hostId] = true;
        try
        {
            if (_options.RequestDrain is { } request)
            {
                try { await request(ct).ConfigureAwait(false); }
                catch (Exception) { /* 通知失败继续走兜底强杀 */ }
            }

            await WaitForExitAsync(state.Pid, _options.DrainingTimeout, ct).ConfigureAwait(false);
            await _executor.KillTreeAsync(state.Pid, ct).ConfigureAwait(false); // 已退出则无害。
        }
        finally
        {
            _draining.TryRemove(hostId, out _);
            _ready.TryRemove(hostId, out _);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// 滚动替换五段式（A10 / P5 步骤 2）：协议兼容预检 → 拉起新宿主 → 等握手就绪
    /// （首条心跳）→ 就绪后 drain 旧宿主（在途任务完成，超时强杀兜底）；
    /// 未就绪/拉起失败 → 树杀新宿主并保留旧实例（验收 P5-3/P5-4）。
    /// </remarks>
    public async Task<OperationResult<string>> ReplaceAsync(string oldHostId, string? newManifestPath, string newToken, string? requiresProtocol, CancellationToken ct)
    {
        // A10 协议兼容预检（fail-closed）：要求范围不被当前版本满足 → 拒绝替换不动旧实例。
        if (requiresProtocol is not null && !ProtocolCompatibility.Satisfies(requiresProtocol))
            return OperationResult<string>.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.orchestrator.protocolIncompatible"),
                Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.ProtocolIncompatible, requiresProtocol, ProtocolCompatibility.Current),
            });

        if (!_hosts.TryGetValue(oldHostId, out var old))
            return OperationResult<string>.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.orchestrator.hostNotFound"),
                Message = string.Format(CultureInfo.CurrentCulture, ApplicationStrings.HostNotFound, oldHostId),
            });

        // 拉起新宿主（引擎/清单沿用旧参数，清单可换=扩展更新入口）。
        var spawn = await SpawnModuleHostAsync(old.Engine, newManifestPath ?? old.ManifestPath, newToken, ct).ConfigureAwait(false);
        if (!spawn.Succeeded)
            return spawn; // 拉起失败：旧实例未动。

        var newId = spawn.Value!;
        if (!await WaitForReadyAsync(newId, _options.ReadyTimeout, ct).ConfigureAwait(false))
        {
            // 未就绪：销毁新宿主，旧实例原样保留（验收 P5-4「保留旧实例」）。
            await RecycleAsync(newId, ct).ConfigureAwait(false);
            return OperationResult<string>.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.orchestrator.hostNotReady"),
                Message = ApplicationStrings.HostNotReady,
            });
        }

        // 就绪后切换：drain 旧宿主（在途任务完成/超时强杀），新宿主已在表接管。
        await DrainAsync(oldHostId, ct).ConfigureAwait(false);
        return OperationResult<string>.Ok(newId);
    }

    // 等待宿主就绪（首条心跳）至多 timeout；轮询 ready 标记（100ms 粒度）。
    private async Task<bool> WaitForReadyAsync(string hostId, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (_ready.ContainsKey(hostId))
                return true;
            await Task.Delay(ExitPollInterval, ct).ConfigureAwait(false);
        }
        return _ready.ContainsKey(hostId);
    }

    // 回收未就绪宿主：摘表 → 树杀进程 → 清就绪标记。
    private async Task RecycleAsync(string hostId, CancellationToken ct)
    {
        if (_hosts.TryRemove(hostId, out var state))
            await _executor.KillTreeAsync(state.Pid, ct).ConfigureAwait(false);
        _ready.TryRemove(hostId, out _);
    }

    /// <inheritdoc />
    public async Task<int> EnforceMemoryLimitsAsync(CancellationToken ct)
    {
        if (_options.MemoryLimitBytes <= 0 || _rssReader is null)
            return 0; // 未配置阈值/无采集面：禁用。

        var now = DateTimeOffset.UtcNow;
        var last = _lastRestartAt;
        if (last is { } l && now - l < _options.RestartCooldown)
            return 0; // 冷却中：防泄漏宿主重启风暴。

        foreach (var (hostId, state) in _hosts)
        {
            var rss = await _rssReader(state.Pid, ct).ConfigureAwait(false);
            if (rss is null || rss <= _options.MemoryLimitBytes)
                continue;

            // 超限：审计（A9，系统级 Module 留空）→ 优雅排空 → 原参数重建（任务无损迁移）。
            if (_audit is not null)
                await _audit.RecordAsync(new AuditEvent
                {
                    Category = AuditCategory.Watchdog,
                    Action = "ModuleHostRestart",
                    Detail = string.Format(CultureInfo.CurrentCulture,
                        "rss {0:F0} MB over limit {1:F0} MB; drained and respawned",
                        rss / 1024.0 / 1024.0, _options.MemoryLimitBytes / 1024.0 / 1024.0),
                }, CancellationToken.None).ConfigureAwait(false);

            await DrainAsync(hostId, ct).ConfigureAwait(false);
            var respawn = await SpawnModuleHostAsync(state.Engine, state.ManifestPath, state.Token, ct).ConfigureAwait(false);
            _lastRestartAt = now;
            // ponytail: 单宿主拓扑下一轮只重启一个；多宿主时升级为每槽位预算（同 A12 服务预算）。
            return respawn.Succeeded ? 1 : 0;
        }
        return 0;
    }

    // 等待进程退出至多 timeout（轮询存活；GetProcessById 抛异常=已退出）。
    private static async Task WaitForExitAsync(int pid, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited)
                    return;
            }
            catch (ArgumentException)
            {
                return; // 进程不存在：已退出。
            }
            await Task.Delay(ExitPollInterval, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task CleanupOrphansAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (id, state) in _hosts)
        {
            // 决策：心跳超时回收残留进程，避免孤儿累积（验收清单 5/6）。
            if (now - state.LastHeartbeat > HeartbeatTimeout)
            {
                await _executor.KillTreeAsync(state.Pid, ct).ConfigureAwait(false);
                _hosts.TryRemove(id, out _);
                _ready.TryRemove(id, out _);
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ActiveHosts() => _hosts.Keys.ToArray();
}
