using System.Collections.Concurrent;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Orchestration;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 滚动更新测试协作件（P5 步骤 2，P12 无 mock 框架手写 stub）。
/// 从 RollingUpdateTests 拆出以守住 400 行红线（文件=测试用例，本文件=可编程替身）。
/// </summary>

/// <summary>内存审计 sink（断言更新/回滚留痕）。</summary>
internal sealed class InMemoryAuditSink : IAuditSink
{
    /// <summary>已记录审计事件（入队序）。</summary>
    public ConcurrentQueue<AuditEvent> Events { get; } = new();

    /// <inheritdoc />
    public Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
    {
        Events.Enqueue(auditEvent);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 生命周期协调器 stub：可编程切换行为（默认成功切换、可注入失败/挂起），
/// 记录调用供断言（StartCalls/LastStartVersion 驱动自动回滚断言）。
/// </summary>
internal sealed class StubLifecycleCoordinator : ILifecycleCoordinator
{
    private readonly ConcurrentDictionary<ModuleFlag, ServiceRuntimeEntry> _running = new();

    /// <summary>切换行为注入点（null=默认成功切到新版本）。</summary>
    public Func<ModuleFlag, string, Task<OperationResult>>? OnSwitch;

    /// <summary>SwitchVersionAsync 调用次数。</summary>
    public int SwitchCalls;

    /// <summary>StartAsync 调用次数（断言自动回滚）。</summary>
    public int StartCalls;

    /// <summary>最近一次 StartAsync 的版本。</summary>
    public string? LastStartVersion;

    /// <summary>设置运行态登记（模拟已运行版本）。</summary>
    public void SetRunning(ModuleFlag flag, string version)
        => _running[flag] = new ServiceRuntimeEntry { Flag = flag, Version = version, Pid = 111 };

    /// <summary>清空运行态登记（模拟服务停摆）。</summary>
    public void ClearRunning(ModuleFlag flag) => _running.TryRemove(flag, out _);

    /// <inheritdoc />
    public ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag)
        => _running.TryGetValue(flag, out var e) ? e : null;

    /// <inheritdoc />
    public Task<OperationResult> SwitchVersionAsync(ModuleFlag flag, string newVersion, OperationSource source, CancellationToken ct)
    {
        Interlocked.Increment(ref SwitchCalls);
        if (OnSwitch is not null)
            return OnSwitch(flag, newVersion);
        SetRunning(flag, newVersion); // 默认：切换成功并运行新版本。
        return Task.FromResult(OperationResult.Ok());
    }

    /// <inheritdoc />
    public Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
    {
        Interlocked.Increment(ref StartCalls);
        LastStartVersion = version;
        SetRunning(flag, version); // 测试设定：回滚拉起总是成功。
        return Task.FromResult(OperationResult.Ok());
    }

    // ---- 以下成员与滚动更新无关（未使用路径，最简实现） ----

    /// <inheritdoc />
    public Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        => Task.FromResult(OperationResult.Ok());

    /// <inheritdoc />
    public Task<OperationResult> RestartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
        => Task.FromResult(OperationResult.Ok());

    /// <inheritdoc />
    /// <inheritdoc />
    public Task<OperationResult> PauseAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        => Task.FromResult(OperationResult.Ok());

    /// <inheritdoc />
    public Task<OperationResult> ResumeAsync(ModuleFlag flag, OperationSource source, CancellationToken ct)
        => Task.FromResult(OperationResult.Ok());

    public bool IsBusy(ModuleFlag flag) => false;

    /// <inheritdoc />
    public IReadOnlyList<OperationSnapshot> ActiveOperations() => Array.Empty<OperationSnapshot>();

    /// <inheritdoc />
    public IReadOnlyList<ServiceRuntimeEntry> RunningServices() => _running.Values.ToArray();

    /// <inheritdoc />
    public Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct)
    {
        ClearRunning(flag);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct)
        => Task.FromResult(new RuntimeReconcileResult());
}

/// <summary>宿主编排 stub：固定活动宿主表，记录 ReplaceAsync 参数（断言 L2 分流）。</summary>
internal sealed class StubHostOrchestrator : IModuleHostOrchestrator
{
    /// <summary>ReplaceAsync 调用次数。</summary>
    public int ReplaceCalls;

    /// <summary>最近一次替换的新清单路径。</summary>
    public string? LastManifest;

    /// <summary>最近一次替换的握手令牌。</summary>
    public string? LastToken;

    /// <summary>最近一次替换的协议要求。</summary>
    public string? LastRequires;

    /// <inheritdoc />
    public IReadOnlyList<string> ActiveHosts() => new[] { "host-1" };

    /// <inheritdoc />
    public Task<OperationResult<string>> ReplaceAsync(string oldHostId, string? newManifestPath, string newToken, string? requiresProtocol, CancellationToken ct)
    {
        Interlocked.Increment(ref ReplaceCalls);
        LastManifest = newManifestPath;
        LastToken = newToken;
        LastRequires = requiresProtocol;
        return Task.FromResult(OperationResult<string>.Ok("host-2"));
    }

    // ---- 以下成员与 L2 编排路径无关（最简实现） ----

    /// <inheritdoc />
    public Task<OperationResult<string>> SpawnModuleHostAsync(string engine, string manifestPath, string token, CancellationToken ct)
        => Task.FromResult(OperationResult<string>.Ok("host-spawned"));

    /// <inheritdoc />
    public void RegisterHeartbeat(string hostId, int pid) { }

    /// <inheritdoc />
    public Task DrainAsync(string hostId, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ForceKillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task CleanupOrphansAsync(CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<int> EnforceMemoryLimitsAsync(CancellationToken ct) => Task.FromResult(0);
}
