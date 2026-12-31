using System.Diagnostics;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Security;
using Serilog;

namespace FlyEnv.NonFunctional.Tests;

/// <summary>
/// GC 占用与延迟审计：热点路径分配量、持续分配下的 GC 暂停时长与各代回收次数、
/// 反复操作后的内存驻留是否线性增长、GC 压力下的操作尾延迟。
/// 为什么单列一类：功能全绿但每次操作分配几 KB，长跑后表现为界面卡顿/内存上涨，
/// 这类回归只有把分配字节、暂停时间、驻留内存钉成数字才看得见。
/// </summary>
[Collection(AuditCollection.Name)]
public sealed class GcLatencyTests
{
    private const string Category = "GC 占用与延迟";

    [Fact(DisplayName = "GC：热点路径混合负载 2 万轮 → 每轮分配在预算内")]
    public void HotPath_AllocationVolume_Bounded()
    {
        var tail = new BoundedTextTail(4096);
        var chunk = new string('y', 256);
        var sink = 0;

        for (var i = 0; i < 1_000; i++)
        {
            if (SiteNameValidator.IsValid("demo.test"))
                sink++;
            tail.Append(chunk);
        }

        var before = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < 20_000; i++)
        {
            if (SiteNameValidator.IsValid("sub-domain.example.test"))
                sink++;
            sink += SanitizeTemplate.Sanitize("nginx-1.28.3-win64").Length;
            tail.Append(chunk);
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        var perIteration = allocated / 20_000.0;
        sink.Should().BeGreaterThan(0);

        AuditMetrics.Record(Category, nameof(HotPath_AllocationVolume_Bounded),
            "allocated_bytes_per_iteration", perIteration, "B/iter", 2048,
            detail: $"iterations=20000 total={allocated}B 混合：校验+转义+尾巴追加");
        perIteration.Should().BeLessThanOrEqualTo(2048, "每轮混合热点操作分配应远低于 2KB");
    }

    [Fact(DisplayName = "GC：10 万次 1KB 短命分配 → 总暂停时长与各代回收次数在预算内")]
    public void GcPauseDuration_UnderSustainedChurn_Bounded()
    {
        var pauseBefore = GC.GetTotalPauseDuration();
        var gen0Before = GC.CollectionCount(0);
        var gen1Before = GC.CollectionCount(1);
        var gen2Before = GC.CollectionCount(2);
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);

        var retained = new List<byte[]>(capacity: 64);
        for (var i = 0; i < 100_000; i++)
        {
            var buffer = new byte[1024];
            buffer[0] = (byte)i;
            if (i % 1_000 == 0)
                retained.Add(buffer);
        }

        retained.Clear();
        var pause = GC.GetTotalPauseDuration() - pauseBefore;
        var gen0 = GC.CollectionCount(0) - gen0Before;
        var gen1 = GC.CollectionCount(1) - gen1Before;
        var gen2 = GC.CollectionCount(2) - gen2Before;
        var allocatedMb = (GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore) / (1024.0 * 1024.0);

        AuditMetrics.Record(Category, nameof(GcPauseDuration_UnderSustainedChurn_Bounded),
            "gc_pause_total_ms", pause.TotalMilliseconds, "ms", 1000,
            detail: $"allocated={allocatedMb:F1}MB gen0={gen0} gen1={gen1} gen2={gen2}");
        AuditMetrics.Record(Category, nameof(GcPauseDuration_UnderSustainedChurn_Bounded),
            "gen0_collections", gen0, "count", 200, detail: $"allocated={allocatedMb:F1}MB");
        AuditMetrics.Record(Category, nameof(GcPauseDuration_UnderSustainedChurn_Bounded),
            "gen2_collections", gen2, "count", 20, detail: $"allocated={allocatedMb:F1}MB");

        pause.TotalMilliseconds.Should().BeLessThanOrEqualTo(1000, "10 万次 1KB 分配的 GC 总暂停应远低于 1 秒");
        gen0.Should().BeLessThanOrEqualTo(200, "100MB 短命分配不应触发过多代回收");
        gen2.Should().BeLessThanOrEqualTo(20, "短命分配不应频繁触发 Full GC");
    }

    [Fact(DisplayName = "GC：两阶段反复保存/加载/发布 → 第二阶段驻留内存不线性增长")]
    public async Task MemoryRetention_RepeatedOperations_NoLinearGrowth()
    {
        var root = TestWorkspace.CreateRoot("gc-retention");
        var logger = new LoggerConfiguration().MinimumLevel.Fatal().CreateLogger();
        var registry = new BackgroundTaskRegistry();
        var bus = new EventBus(logger, registry);
        var received = 0;
        var sub = bus.Subscribe<ConfigChanged>((_, _) =>
        {
            Interlocked.Increment(ref received);
            return Task.CompletedTask;
        });
        try
        {
            var store = new RuntimeStore(new PathConfiguration(root));
            var entry = new ServiceRuntimeEntry
            {
                Flag = new ModuleFlag("nginx"),
                Version = "1.0.0",
                Pid = 1234,
                State = ServiceRunState.Running,
                StartedAt = DateTimeOffset.UtcNow,
                InstallPath = Path.Combine(root, "modules", "nginx", "1.0.0"),
                Ports = new[] { 8080 },
            };

            async Task<long> RunPhaseAsync()
            {
                for (var i = 0; i < 100; i++)
                {
                    await store.SaveAsync(entry, CancellationToken.None);
                    _ = await store.LoadAllAsync(CancellationToken.None);
                    await bus.PublishAsync(new ConfigChanged { Scope = "retain" }, CancellationToken.None);
                    _ = SanitizeTemplate.Sanitize("nginx-1.28.3-win64");
                }

                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                return GC.GetTotalMemory(forceFullCollection: true);
            }

            var afterFirst = await RunPhaseAsync();
            var afterSecond = await RunPhaseAsync();
            var growth = afterSecond - afterFirst;

            AuditMetrics.Record(Category, nameof(MemoryRetention_RepeatedOperations_NoLinearGrowth),
                "retained_bytes_after_phase1", afterFirst, "B", long.MaxValue,
                detail: "阶段 1 结束（含 JIT/静态初始化）");
            AuditMetrics.Record(Category, nameof(MemoryRetention_RepeatedOperations_NoLinearGrowth),
                "retained_growth_phase2_bytes", growth, "B", 8 * 1024 * 1024,
                detail: $"phase1={afterFirst}B phase2={afterSecond}B");
            growth.Should().BeLessThan(8 * 1024 * 1024, "第二阶段驻留内存增长应远小于 8MB（无线性泄漏）");
            Volatile.Read(ref received).Should().BeGreaterThan(0, "发布的事件应被订阅者消费");
        }
        finally
        {
            sub.Dispose();
            await registry.WaitAllAsync(TimeSpan.FromSeconds(5));
            TestWorkspace.TryDelete(root);
        }
    }

    [Fact(DisplayName = "GC：GC 压力下（每 20 轮强制回收）热点操作 p95 延迟仍在预算内")]
    public void Latency_UnderGcPressure_P95Bounded()
    {
        var tail = new BoundedTextTail(8192);
        var chunk = new string('z', 512);
        var sink = 0;
        var samples = new List<double>(capacity: 200);
        var gen0Before = GC.CollectionCount(0);

        for (var i = 0; i < 200; i++)
        {
            var garbage = new byte[64 * 1024];
            garbage[0] = (byte)i;
            if (i % 20 == 0)
                GC.Collect(0);

            var begin = Stopwatch.GetTimestamp();
            if (SiteNameValidator.IsValid("gc-pressure.test"))
                sink++;
            tail.Append(chunk);
            sink += SanitizeTemplate.Sanitize("nginx-1.28.3").Length;
            samples.Add(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
        }

        samples.Sort();
        var p95 = samples[(int)Math.Ceiling((samples.Count - 1) * 0.95)];
        var gen0 = GC.CollectionCount(0) - gen0Before;

        sink.Should().BeGreaterThan(0);
        AuditMetrics.Record(Category, nameof(Latency_UnderGcPressure_P95Bounded),
            "p95_ms_under_gc_pressure", p95, "ms", 50,
            detail: $"samples=200 gen0={gen0} 每 20 轮强制 GC.Collect(0)");
        AuditMetrics.Record(Category, nameof(Latency_UnderGcPressure_P95Bounded),
            "gen0_collections", gen0, "count", 200, detail: "含 10 次强制回收");
        p95.Should().BeLessThanOrEqualTo(50, "GC 压力下的热点操作 p95 不应超过 50ms");
    }
}
