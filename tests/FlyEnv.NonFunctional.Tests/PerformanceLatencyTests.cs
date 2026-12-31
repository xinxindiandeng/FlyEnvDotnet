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
/// 性能与延迟审计：热点路径给出 p50/p95/吞吐，预算只是红线，数值写进 metrics.jsonl。
/// 为什么不能只看成功/失败：一个"通过"的校验器可能每次花 50ms，在批量渲染站点/轮询运行态时
/// 会把界面拖住；只有把 p95 与吞吐钉住，性能回归才会在 CI 里显形。
/// </summary>
[Collection(AuditCollection.Name)]
public sealed class PerformanceLatencyTests
{
    private const string Category = "性能与延迟";

    [Fact(DisplayName = "性能：站点名校验 5 万次 → p95 与吞吐在预算内，且判定结果正确")]
    public void SiteNameValidation_LatencyAndThroughput()
    {
        const string valid = "sub-domain.example.test";
        const string invalid = "bad name; include /etc/passwd";
        SiteNameValidator.IsValid(valid).Should().BeTrue();
        SiteNameValidator.IsValid(invalid).Should().BeFalse();
        var sink = 0;

        // 注意：Perf.Measure 内部含 warmup，sink 会累计 warmup + iterations 次，
        // 所以这里断言「计时期间合法名持续判真（sink 增长）」，而不是一个写死的总数。
        var report = Perf.Measure(() =>
        {
            if (SiteNameValidator.IsValid(valid))
                sink++;
            if (SiteNameValidator.IsValid(invalid))
                sink += 100;
        }, warmup: 1_000, iterations: 50_000);

        sink.Should().BeGreaterThan(0, "计时期间合法名必须持续判真——计时不能替代正确性");
        AuditMetrics.AssertP95(Category, nameof(SiteNameValidation_LatencyAndThroughput), report, 0.5,
            "校验是纯字符扫描，单次不应出现毫秒级延迟");
        AuditMetrics.Record(Category, nameof(SiteNameValidation_LatencyAndThroughput), "throughput_pairs_per_second",
            report.OpsPerSecond, "pairs/s", 100_000, higherIsBetter: true,
            detail: $"iterations={report.Samples}（每次含 1 合法 + 1 非法）");
        report.OpsPerSecond.Should().BeGreaterThanOrEqualTo(100_000, "校验吞吐不应低于 10 万对/秒");
    }

    [Fact(DisplayName = "性能：模板转义 2 万次 → 输出只含白名单字符且 p95 在预算内")]
    public void SanitizeTemplate_LatencyAndOutput()
    {
        const string input = "nginx; rm -rf / $(id) `whoami` | & \"' \r\n ..\\/x";
        const string expected = "nginxrm-rfidwhoami..x";
        SanitizeTemplate.Sanitize(input).Should().Be(expected, "转义结果必须稳定为白名单字符拼接");
        var sink = 0;

        var report = Perf.Measure(() => sink += SanitizeTemplate.Sanitize(input).Length, warmup: 1_000, iterations: 20_000);

        sink.Should().BeGreaterThan(0, "计时期间转义必须持续产出结果");
        AuditMetrics.AssertP95(Category, nameof(SanitizeTemplate_LatencyAndOutput), report, 0.5,
            "模板转义是线性扫描，单次不应出现毫秒级延迟");
        AuditMetrics.Record(Category, nameof(SanitizeTemplate_LatencyAndOutput), "throughput_per_second",
            report.OpsPerSecond, "ops/s", 100_000, higherIsBetter: true, detail: $"iterations={report.Samples}");
        report.OpsPerSecond.Should().BeGreaterThanOrEqualTo(100_000, "转义吞吐不应低于 10 万次/秒");
    }

    [Fact(DisplayName = "性能：事件发布（有订阅者）2 万次 → 发布路径 p95 与吞吐在预算内")]
    public async Task EventBusPublish_LatencyAndThroughput()
    {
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
            var evt = new ConfigChanged { Scope = "perf" };
            var report = Perf.Measure(() => bus.PublishAsync(evt, CancellationToken.None), warmup: 1_000, iterations: 20_000);

            AuditMetrics.AssertP95(Category, nameof(EventBusPublish_LatencyAndThroughput), report, 0.5,
                "发布方只做 TryWrite，不应被订阅者处理拖住");
            AuditMetrics.Record(Category, nameof(EventBusPublish_LatencyAndThroughput), "throughput_per_second",
                report.OpsPerSecond, "events/s", 50_000, higherIsBetter: true, detail: $"iterations={report.Samples}");
            report.OpsPerSecond.Should().BeGreaterThanOrEqualTo(50_000, "事件发布吞吐不应低于 5 万条/秒");

            // 发布是异步扇出：等到至少一条被消费，证明发布路径确实把事件送到了订阅者。
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (Volatile.Read(ref received) == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Volatile.Read(ref received).Should().BeGreaterThan(0, "发布的事件必须能被订阅者收到");
        }
        finally
        {
            sub.Dispose();
            await registry.WaitAllAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact(DisplayName = "性能：运行态保存+读取往返 30 次 → p95 在预算内且内容一致")]
    public async Task RuntimeStoreRoundTrip_Latency()
    {
        var root = TestWorkspace.CreateRoot("perf-runtime");
        try
        {
            var store = new RuntimeStore(new PathConfiguration(root));
            var entry = new ServiceRuntimeEntry
            {
                Flag = new ModuleFlag("nginx"),
                Version = "1.0.0",
                Pid = 4321,
                State = ServiceRunState.Running,
                StartedAt = DateTimeOffset.UtcNow,
                InstallPath = Path.Combine(root, "modules", "nginx", "1.0.0"),
                Ports = new[] { 8080 },
            };

            var report = await Perf.MeasureAsync(async () =>
            {
                await store.SaveAsync(entry, CancellationToken.None);
                var all = await store.LoadAllAsync(CancellationToken.None);
                if (all.Count != 1 || all[0].Version != "1.0.0" || all[0].Pid != 4321)
                    throw new InvalidOperationException("运行态往返内容不一致");
            }, warmup: 2, iterations: 30);

            AuditMetrics.AssertP95(Category, nameof(RuntimeStoreRoundTrip_Latency), report, 500,
                "运行态保存+读取是本地文件 I/O（含 0600 权限与原子替换），单次不应超过 500ms");
            AuditMetrics.Record(Category, nameof(RuntimeStoreRoundTrip_Latency), "roundtrip_per_second",
                report.OpsPerSecond, "ops/s", 2, higherIsBetter: true, detail: $"iterations={report.Samples}");
            (await store.LoadAllAsync(CancellationToken.None)).Should().ContainSingle();
        }
        finally
        {
            TestWorkspace.TryDelete(root);
        }
    }

    [Fact(DisplayName = "性能：有界文本尾巴追加 2 万次 → p95 在预算内且保留长度有界")]
    public void BoundedTextTail_AppendLatency()
    {
        var tail = new BoundedTextTail(4096);
        var chunk = new string('x', 512);

        var report = Perf.Measure(() => tail.Append(chunk), warmup: 500, iterations: 20_000);

        var retained = tail.Read().Length;
        retained.Should().BeGreaterThan(0);
        retained.Should().BeLessThanOrEqualTo(8192, "保留长度不得超过容量的两倍");
        AuditMetrics.AssertP95(Category, nameof(BoundedTextTail_AppendLatency), report, 0.5,
            "有界尾巴追加是摊还 O(1)，不应随容量增长退化");
        AuditMetrics.Record(Category, nameof(BoundedTextTail_AppendLatency), "retained_chars", retained, "chars", 8192,
            detail: $"capacity=4096 appended={20_000 * 512}");
    }
}
