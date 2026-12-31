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
/// 运行效率审计：热点路径的托管分配量、批量加载吞吐、有界结构的内存上界。
/// 为什么用分配字节而不是只看耗时：耗时受机器负载影响大，分配量是代码结构的直接反映——
/// 一次校验悄悄多 new 一个对象，十万次调用就是十万个短命对象，最终表现为 GC 抖动。
/// </summary>
[Collection(AuditCollection.Name)]
public sealed class EfficiencyTests
{
    private const string Category = "运行效率";

    [Fact(DisplayName = "效率：站点名校验 2 万次 → 每次调用分配在预算内（纯字符扫描应近零分配）")]
    public void SiteNameValidator_AllocationPerCall_Bounded()
    {
        const string name = "sub-domain.example.test";
        SiteNameValidator.IsValid(name).Should().BeTrue();
        var sink = 0;

        var bytesPerCall = Perf.AllocatedBytesPerCall(() =>
        {
            if (SiteNameValidator.IsValid(name))
                sink++;
        }, warmup: 1_000, iterations: 20_000);

        sink.Should().BeGreaterThan(0, "计时期间校验必须持续执行并判真");
        AuditMetrics.Record(Category, nameof(SiteNameValidator_AllocationPerCall_Bounded),
            "allocated_bytes_per_call", bytesPerCall, "B/call", 64, detail: $"iterations=20000 input_len={name.Length}");
        bytesPerCall.Should().BeLessThanOrEqualTo(64, "纯字符扫描不应为每次校验分配托管对象");
    }

    [Fact(DisplayName = "效率：模板转义 2 万次 → 每次调用分配不超过 512B")]
    public void SanitizeTemplate_AllocationPerCall_Bounded()
    {
        const string input = "nginx-1.28.3-win64";
        var sink = 0;

        var bytesPerCall = Perf.AllocatedBytesPerCall(() => sink += SanitizeTemplate.Sanitize(input).Length,
            warmup: 1_000, iterations: 20_000);

        sink.Should().BeGreaterThan(0);
        AuditMetrics.Record(Category, nameof(SanitizeTemplate_AllocationPerCall_Bounded),
            "allocated_bytes_per_call", bytesPerCall, "B/call", 512, detail: $"iterations=20000 input_len={input.Length}");
        bytesPerCall.Should().BeLessThanOrEqualTo(512, "一次转义只应分配一个 StringBuilder 与结果串");
    }

    [Fact(DisplayName = "效率：事件总线无订阅者发布 2 万次 → 每次分配不超过 128B")]
    public void EventBus_NoSubscriber_Publish_AllocationBounded()
    {
        var logger = new LoggerConfiguration().MinimumLevel.Fatal().CreateLogger();
        var bus = new EventBus(logger, new BackgroundTaskRegistry());
        var evt = new ConfigChanged { Scope = "alloc" };

        var bytesPerCall = Perf.AllocatedBytesPerCall(() => bus.PublishAsync(evt, CancellationToken.None),
            warmup: 1_000, iterations: 20_000);

        AuditMetrics.Record(Category, nameof(EventBus_NoSubscriber_Publish_AllocationBounded),
            "allocated_bytes_per_call", bytesPerCall, "B/call", 128, detail: "iterations=20000 无订阅者");
        bytesPerCall.Should().BeLessThanOrEqualTo(128, "无订阅者时发布应直接返回已完成任务，不分配");
    }

    [Fact(DisplayName = "效率：有界文本尾巴追加 4MB → 保留字符有界，追加阶段零托管分配")]
    public void BoundedTextTail_MemoryStaysBounded_UnderLargeAppendVolume()
    {
        const int capacity = 8192;
        var tail = new BoundedTextTail(capacity);
        var chunk = new string('x', 1024);

        // 预热到稳定态，再测追加阶段的分配。
        for (var i = 0; i < 64; i++)
            tail.Append(chunk);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 4096; i++)
            tail.Append(chunk);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var retained = tail.Read().Length;

        retained.Should().BeLessThanOrEqualTo(capacity * 2, "保留字符不得超过容量的两倍");
        retained.Should().BeGreaterThan(0);
        AuditMetrics.Record(Category, nameof(BoundedTextTail_MemoryStaysBounded_UnderLargeAppendVolume),
            "retained_chars", retained, "chars", capacity * 2, detail: $"capacity={capacity} appended={4096 * 1024}");
        AuditMetrics.Record(Category, nameof(BoundedTextTail_MemoryStaysBounded_UnderLargeAppendVolume),
            "allocated_bytes_total", allocated, "B", 64 * 1024,
            detail: "追加 4MB 文本期间的总分配（环形缓冲：应为零分配）");
        allocated.Should().BeLessThan(64 * 1024,
            "环形缓冲追加阶段不应分配；早先 StringBuilder 方案实测 4MB 追加会产生 8.4MB 分配");
    }

    [Fact(DisplayName = "效率：运行态批量加载 200 条 → p95 与每秒加载次数在预算内")]
    public async Task RuntimeStore_LoadAll_ScalesWithEntries()
    {
        var root = TestWorkspace.CreateRoot("eff-runtime");
        try
        {
            var store = new RuntimeStore(new PathConfiguration(root));
            for (var i = 0; i < 200; i++)
            {
                await store.SaveAsync(new ServiceRuntimeEntry
                {
                    Flag = new ModuleFlag("svc-" + i),
                    Version = "1.0." + i,
                    Pid = 1000 + i,
                    State = ServiceRunState.Running,
                    StartedAt = DateTimeOffset.UtcNow,
                    InstallPath = Path.Combine(root, "modules", "svc-" + i),
                    Ports = new[] { 9000 + i },
                }, CancellationToken.None);
            }

            var report = await Perf.MeasureAsync(async () =>
            {
                var all = await store.LoadAllAsync(CancellationToken.None);
                if (all.Count != 200)
                    throw new InvalidOperationException($"加载条数不对：{all.Count}");
            }, warmup: 1, iterations: 10);

            AuditMetrics.AssertP95(Category, nameof(RuntimeStore_LoadAll_ScalesWithEntries), report, 1000,
                "加载 200 份运行态文件（每份独立 JSON）应在 1s 内完成");
            AuditMetrics.Record(Category, nameof(RuntimeStore_LoadAll_ScalesWithEntries),
                "loads_per_second", report.OpsPerSecond, "loads/s", 5, higherIsBetter: true,
                detail: "每次加载 200 个运行态文件");
            report.OpsPerSecond.Should().BeGreaterThanOrEqualTo(5, "200 条运行态的批量加载吞吐不应低于 5 次/秒");
        }
        finally
        {
            TestWorkspace.TryDelete(root);
        }
    }
}
