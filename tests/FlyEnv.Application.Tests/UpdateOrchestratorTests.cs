using System.Collections.Concurrent;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Json;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Snapshot;
using FlyEnv.Application.Updates;
using FlyEnv.Core.Events;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Storage;
using Serilog;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// A8 更新编排测试（P5 步骤 1：L0 快照热更 + L1 资产原子替换）。
/// 覆盖验收 P5-1（热更秒级生效 + 非热更键提示重启 + 重启装载闭环）与
/// P5-2（语言包/manifest 原子替换、损坏校验拒绝、应用失败回滚）。
/// 真实依赖（SnapshotCenter + EventBus + AtomicFileStore + 真实临时目录），P12 无 mock 框架。
/// </summary>
public sealed class UpdateOrchestratorTests : IDisposable
{
    private readonly string _dir;
    private readonly BackgroundTaskRegistry _registry = new();
    private readonly InMemoryAuditSink _audit = new();
    private readonly ConcurrentQueue<ConfigChanged> _configEvents = new();
    private readonly ConcurrentQueue<AssetReplaced> _assetEvents = new();
    private ISnapshotCenter _snapshots = null!;
    private IEventBus _bus = null!;
    private PathConfiguration _paths = null!;
    private UpdateOrchestrator _orchestrator = null!;

    /// <summary>建临时运行目录与编排器（配置快照已装载）。</summary>
    public UpdateOrchestratorTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "updates-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        NewOrchestrator().GetAwaiter().GetResult();
    }

    /// <summary>清理临时目录与后台任务。</summary>
    public void Dispose()
    {
        _registry.CancelAllAsync().GetAwaiter().GetResult();
        Directory.Delete(_dir, recursive: true);
    }

    // 构造编排器（真实总线 + 原子存储；装载持久化配置进快照=组合根 StartAsync 对等）。
    private async Task NewOrchestrator()
    {
        var logger = new LoggerConfiguration().CreateLogger();
        _bus = new EventBus(logger, _registry);
        _bus.Subscribe<ConfigChanged>((e, _) => { _configEvents.Enqueue(e); return Task.CompletedTask; });
        _bus.Subscribe<AssetReplaced>((e, _) => { _assetEvents.Enqueue(e); return Task.CompletedTask; });
        _snapshots = new SnapshotCenter();
        _paths = new PathConfiguration(_dir);
        _orchestrator = new UpdateOrchestrator(_snapshots, _bus, _audit, _paths,
            new AtomicFileStore(ApplicationJsonContext.Default));
        await _orchestrator.LoadPersistedAsync(CancellationToken.None);
    }

    // 等待 ConfigChanged 事件达数（EventBus 订阅循环异步消费，广播可滞后于返回；
    // 5s 上限防满负载并行下偶发超时抖动）。
    private async Task<int> AwaitConfigEventsAsync(int expected, int timeoutMs = 5000)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (System.Environment.TickCount64 < deadline && _configEvents.Count < expected)
            await Task.Delay(20);
        return _configEvents.Count;
    }

    // 等待 AssetReplaced 事件达数。
    private async Task<int> AwaitAssetEventsAsync(int expected, int timeoutMs = 5000)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (System.Environment.TickCount64 < deadline && _assetEvents.Count < expected)
            await Task.Delay(20);
        return _assetEvents.Count;
    }

    [Fact]
    public async Task MixedKeys_Should_Split_HotReload_And_RestartRequired()
    {
        var result = await _orchestrator.ApplyL0Async(new ConfigChangeSet
        {
            Changed = new Dictionary<string, string>
            {
                ["monitoring.l1IntervalSec"] = "5",
                ["ipc.pipeName"] = "flyenv-x",
            },
        }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Value!.AppliedKeys.Should().Contain("monitoring.l1IntervalSec");
        result.Value!.AppliedKeys.Should().NotContain("ipc.pipeName");
        result.Value!.RestartRequiredKeys.Should().ContainSingle().Which.Should().Be("ipc.pipeName");

        // 快照（当前生效）只含热更键。
        var snapshot = _snapshots.Get<ConfigSnapshot>(UpdateOrchestrator.ConfigStoreName);
        snapshot!.Values.Should().ContainKey("monitoring.l1IntervalSec");
        snapshot.Values.Should().NotContainKey("ipc.pipeName");

        // 持久化（期望配置）两键都在。
        var persisted = await new AtomicFileStore(ApplicationJsonContext.Default)
            .LoadJsonAsync<ConfigSnapshot>(Path.Combine(_dir, "config.json"), CancellationToken.None);
        persisted!.Values.Should().ContainKey("monitoring.l1IntervalSec");
        persisted.Values.Should().ContainKey("ipc.pipeName");

        // 广播 + 审计（验收 P5-1 前半：秒级生效）。
        (await AwaitConfigEventsAsync(1)).Should().Be(1);
        _audit.Events.Should().ContainSingle(e => e.Action == "ApplyL0");
    }

    [Fact]
    public async Task RemovedHotKey_Should_Disappear_From_Snapshot()
    {
        await _orchestrator.ApplyL0Async(new ConfigChangeSet
        {
            Changed = new Dictionary<string, string> { ["watchdog.enabled"] = "true" },
        }, CancellationToken.None);

        var result = await _orchestrator.ApplyL0Async(new ConfigChangeSet
        {
            Removed = new[] { "watchdog.enabled" },
        }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Value!.AppliedKeys.Should().ContainSingle().Which.Should().Be("watchdog.enabled");
        var snapshot = _snapshots.Get<ConfigSnapshot>(UpdateOrchestrator.ConfigStoreName);
        snapshot!.Values.Should().NotContainKey("watchdog.enabled");
    }

    [Fact]
    public async Task RestartKeys_Should_Effect_After_Reload()
    {
        await _orchestrator.ApplyL0Async(new ConfigChangeSet
        {
            Changed = new Dictionary<string, string> { ["paths.modulesDir"] = "/opt/modules" },
        }, CancellationToken.None);
        _snapshots.Get<ConfigSnapshot>(UpdateOrchestrator.ConfigStoreName)!.Values
            .Should().NotContainKey("paths.modulesDir"); // 未重启不生效。

        // 模拟重启：同目录新建编排器装载 config.json（组合根 StartAsync 对等）。
        await NewOrchestrator();
        _snapshots.Get<ConfigSnapshot>(UpdateOrchestrator.ConfigStoreName)!.Values
            .Should().Contain(new KeyValuePair<string, string>("paths.modulesDir", "/opt/modules")); // 装载后生效。
    }

    [Fact]
    public async Task EmptyChangeSet_Should_Return_Ok_Without_SideEffects()
    {
        var result = await _orchestrator.ApplyL0Async(new ConfigChangeSet(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Value!.AppliedKeys.Should().BeEmpty();
        result.Value!.RestartRequiredKeys.Should().BeEmpty();
        _configEvents.Should().BeEmpty();
        _audit.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task LanguagePack_Should_Replace_Register_And_Broadcast()
    {
        var key = "test.pack." + Guid.NewGuid().ToString("N")[..8];
        var target = Path.Combine(_dir, "assets", "lang");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "zh-CN.json"), "{\"" + key + "\":\"旧值\"}");

        var source = Path.Combine(_dir, "src-lang");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "zh-CN.json"), "{\"" + key + "\":\"新值\"}");

        var result = await _orchestrator.ApplyL1Async(new AssetPackage
        {
            Kind = AssetKind.LanguagePack,
            SourceDir = source,
            EntryFile = "zh-CN.json",
        }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        // 目录已切换 + 内存态秒级生效（StringCatalog 重注册）。
        (await File.ReadAllTextAsync(Path.Combine(target, "zh-CN.json"))).Should().Contain("新值");
        FlyEnv.Core.Localization.StringCatalog.Get(key).Should().Be("新值");
        (await AwaitAssetEventsAsync(1)).Should().Be(1);
        _audit.Events.Should().ContainSingle(e => e.Action == "ApplyL1");
    }

    [Fact]
    public async Task CorruptEntry_Should_Fail_Before_Switch()
    {
        var target = Path.Combine(_dir, "assets", "lang");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "zh-CN.json"), "{\"k\":\"旧\"}");

        var source = Path.Combine(_dir, "src-bad");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "zh-CN.json"), "{ not json");

        var result = await _orchestrator.ApplyL1Async(new AssetPackage
        {
            Kind = AssetKind.LanguagePack,
            SourceDir = source,
            EntryFile = "zh-CN.json",
        }, CancellationToken.None);

        // 校验在切换前失败：目标不动、不广播、不审计。
        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.assetInvalid");
        (await File.ReadAllTextAsync(Path.Combine(target, "zh-CN.json"))).Should().Contain("旧");
        _assetEvents.Should().BeEmpty();
        _audit.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task NullValueEntry_Should_Rollback_To_OldDirectory()
    {
        var key = "test.null." + Guid.NewGuid().ToString("N")[..8];
        var target = Path.Combine(_dir, "assets", "lang");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "zh-CN.json"), "{\"k\":\"旧\"}");

        // 结构合法但含 null 值：校验放行 → 切换成功 → 注册抛 → 回滚（验收 P5-2 失败回滚）。
        var source = Path.Combine(_dir, "src-null");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "zh-CN.json"), "{\"" + key + "\":null}");

        var result = await _orchestrator.ApplyL1Async(new AssetPackage
        {
            Kind = AssetKind.LanguagePack,
            SourceDir = source,
            EntryFile = "zh-CN.json",
        }, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Code.Should().Be("app.update.assetApplyFailed");
        (await File.ReadAllTextAsync(Path.Combine(target, "zh-CN.json"))).Should().Contain("旧"); // 旧目录复位。
        Directory.Exists(target + ".bak").Should().BeFalse(); // 备份已消费。
        Directory.Exists(target + ".staging").Should().BeFalse(); // staging 清理。
    }

    [Fact]
    public async Task Manifest_Should_Validate_Structure_And_Replace()
    {
        var target = Path.Combine(_dir, "assets", "manifest");

        // 结构不合法（缺 modules 数组）：拒绝。
        var badSource = Path.Combine(_dir, "src-m-bad");
        Directory.CreateDirectory(badSource);
        await File.WriteAllTextAsync(Path.Combine(badSource, "manifest.json"), "{\"foo\":1}");
        (await _orchestrator.ApplyL1Async(new AssetPackage
        {
            Kind = AssetKind.DeclarativeManifest,
            SourceDir = badSource,
            EntryFile = "manifest.json",
        }, CancellationToken.None)).Succeeded.Should().BeFalse();

        // 合法清单：替换就位（ModuleHostClient.CollectModules 同约定）。
        var source = Path.Combine(_dir, "src-m");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "manifest.json"), "{\"modules\":[\"nginx\",\"redis\"]}");
        var result = await _orchestrator.ApplyL1Async(new AssetPackage
        {
            Kind = AssetKind.DeclarativeManifest,
            SourceDir = source,
            EntryFile = "manifest.json",
        }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        File.Exists(Path.Combine(target, "manifest.json")).Should().BeTrue();
        (await AwaitAssetEventsAsync(1)).Should().Be(1);
    }

    /// <summary>内存审计 sink（断言 L0/L1 留痕用）。</summary>
    private sealed class InMemoryAuditSink : IAuditSink
    {
        public ConcurrentQueue<AuditEvent> Events { get; } = new();

        public Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
        {
            Events.Enqueue(auditEvent);
            return Task.CompletedTask;
        }
    }

    // ---------------- H1 restart-pending 消费（P7 步骤 5） ----------------

    // 写入 restart-pending 标记（core/restart-pending.txt）。
    private void WritePending(string version)
    {
        var pending = _paths.Resolve("core/restart-pending.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(pending)!);
        File.WriteAllText(pending, version);
    }

    [Fact(DisplayName = "H1 消费：无待定 → 返回 null 且不留痕")]
    public async Task Consume_NoPending_Should_ReturnNull()
    {
        var version = await _orchestrator.ConsumeRestartPendingAsync(CancellationToken.None);

        version.Should().BeNull();
        _audit.Events.Should().BeEmpty(); // 无待定不做任何事
    }

    [Fact(DisplayName = "H1 消费：有待定 → 返回版本并清标记 + 审计留痕")]
    public async Task Consume_Pending_Should_ReturnVersion_And_Clear()
    {
        WritePending("9.0.1");

        var version = await _orchestrator.ConsumeRestartPendingAsync(CancellationToken.None);

        version.Should().Be("9.0.1");
        _orchestrator.RestartPending.Should().BeFalse(); // 标记已清
        _audit.Events.Should().ContainSingle(e => e.Action == "ConsumeRestartPending");
    }
}
