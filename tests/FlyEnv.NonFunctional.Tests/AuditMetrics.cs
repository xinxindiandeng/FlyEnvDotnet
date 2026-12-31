using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace FlyEnv.NonFunctional.Tests;

/// <summary>
/// 非功能审计的共享集合：所有测量类都放进同一个 xUnit collection 且禁用并行。
/// 为什么：延迟/GC 暂停/线程池观测会被同进程里别的用例污染（并行跑时一台 CI runner 上
/// 同时压着几个测试类的负载，p95 与暂停时间都会失真）。串行后指标才有可比性。
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AuditCollection
{
    /// <summary>集合名。</summary>
    public const string Name = "nonfunctional-audit";
}

/// <summary>一次延迟采样的统计结果（毫秒 / 每秒操作数）。</summary>
/// <param name="Samples">采样数。</param>
/// <param name="P50Ms">50 分位延迟（毫秒）。</param>
/// <param name="P95Ms">95 分位延迟（毫秒）。</param>
/// <param name="MaxMs">最大延迟（毫秒）。</param>
/// <param name="MeanMs">平均延迟（毫秒）。</param>
/// <param name="OpsPerSecond">吞吐（次/秒）。</param>
internal sealed record LatencyReport(int Samples, double P50Ms, double P95Ms, double MaxMs, double MeanMs, double OpsPerSecond);

/// <summary>
/// 度量工具：延迟采样、分配字节采样、指标落盘。
/// 「不能只有成功失败」= 每个用例都要把测到的数值写进 metrics.jsonl，
/// CI 再把它渲染成审计表；断言只是预算红线。
/// </summary>
internal static class AuditMetrics
{
    private static readonly object Gate = new();
    private static readonly string MetricsFile = ResolveFile();

    /// <summary>指标文件路径（CI 作为 artifact 上传）。</summary>
    public static string FilePath => MetricsFile;

    private static string ResolveFile()
    {
        // 优先用 CI 指定的目录（workflow 里指向 out/audit-metrics）；本地跑测试时落临时目录。
        var dir = Environment.GetEnvironmentVariable("FLYENV_AUDIT_METRICS_DIR");
        if (string.IsNullOrWhiteSpace(dir))
            dir = Path.Combine(Path.GetTempPath(), "flyenv-audit-metrics");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "metrics.jsonl");
    }

    /// <summary>
    /// 记录一条指标。
    /// </summary>
    /// <param name="category">审计分类（性能与延迟 / 线程调度 / 安全 / 运行效率 / 并发 / GC / 本地多用户并发）。</param>
    /// <param name="test">用例名（指标归属）。</param>
    /// <param name="metric">指标名（如 p95_ms / allocated_bytes_per_call / max_concurrent）。</param>
    /// <param name="value">测到的值。</param>
    /// <param name="unit">单位。</param>
    /// <param name="budget">预算红线。</param>
    /// <param name="higherIsBetter">true=越大越好（吞吐/并发数）；false=越小越好（延迟/分配/暂停）。</param>
    /// <param name="detail">补充说明（采样数、负载等）。</param>
    public static void Record(
        string category,
        string test,
        string metric,
        double value,
        string unit,
        double budget,
        bool higherIsBetter = false,
        string detail = "")
    {
        var withinBudget = higherIsBetter ? value >= budget : value <= budget;
        var line = JsonSerializer.Serialize(new
        {
            category,
            test,
            metric,
            value = Math.Round(value, 4),
            unit,
            budget,
            higherIsBetter,
            withinBudget,
            detail,
        });
        lock (Gate)
        {
            File.AppendAllText(MetricsFile, line + "\n");
        }
    }

    /// <summary>把一次延迟采样按预算落盘并断言 p95 不超预算。</summary>
    /// <param name="category">审计分类。</param>
    /// <param name="test">用例名。</param>
    /// <param name="report">延迟统计。</param>
    /// <param name="p95BudgetMs">p95 预算（毫秒）。</param>
    /// <param name="why">断言失败时的业务解释。</param>
    public static void AssertP95(string category, string test, LatencyReport report, double p95BudgetMs, string why)
    {
        Record(category, test, "p95_ms", report.P95Ms, "ms", p95BudgetMs,
            detail: string.Create(
                CultureInfo.InvariantCulture,
                $"samples={report.Samples} p50={report.P50Ms:F3}ms max={report.MaxMs:F3}ms mean={report.MeanMs:F3}ms ops/s={report.OpsPerSecond:F0}"));
        report.P95Ms.Should().BeLessThanOrEqualTo(
            p95BudgetMs,
            string.Create(CultureInfo.InvariantCulture, $"{why}（p95={report.P95Ms:F3}ms，预算 {p95BudgetMs}ms）"));
    }
}

/// <summary>延迟与分配采样器。</summary>
internal static class Perf
{
    /// <summary>同步操作：预热后逐次计时。</summary>
    /// <param name="action">被测操作。</param>
    /// <param name="warmup">预热次数（排除 JIT 与首次分配）。</param>
    /// <param name="iterations">采样次数。</param>
    /// <returns>统计结果。</returns>
    public static LatencyReport Measure(Action action, int warmup = 200, int iterations = 2000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterations);
        for (var i = 0; i < warmup; i++)
            action();

        var samples = new long[iterations];
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < iterations; i++)
        {
            var begin = Stopwatch.GetTimestamp();
            action();
            samples[i] = Stopwatch.GetTimestamp() - begin;
        }

        var elapsed = Stopwatch.GetElapsedTime(started);
        return Summarize(samples, elapsed);
    }

    /// <summary>异步操作：预热后逐次计时。</summary>
    /// <param name="action">被测异步操作。</param>
    /// <param name="warmup">预热次数。</param>
    /// <param name="iterations">采样次数。</param>
    /// <returns>统计结果。</returns>
    public static async Task<LatencyReport> MeasureAsync(Func<Task> action, int warmup = 3, int iterations = 20)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterations);
        for (var i = 0; i < warmup; i++)
            await action().ConfigureAwait(false);

        var samples = new long[iterations];
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < iterations; i++)
        {
            var begin = Stopwatch.GetTimestamp();
            await action().ConfigureAwait(false);
            samples[i] = Stopwatch.GetTimestamp() - begin;
        }

        var elapsed = Stopwatch.GetElapsedTime(started);
        return Summarize(samples, elapsed);
    }

    /// <summary>每次调用的托管分配字节（当前线程）。</summary>
    /// <param name="action">被测操作。</param>
    /// <param name="warmup">预热次数。</param>
    /// <param name="iterations">采样次数。</param>
    /// <returns>平均每次调用分配字节数。</returns>
    public static double AllocatedBytesPerCall(Action action, int warmup, int iterations)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(iterations);
        for (var i = 0; i < warmup; i++)
            action();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
            action();
        var after = GC.GetAllocatedBytesForCurrentThread();
        return (after - before) / (double)iterations;
    }

    private static LatencyReport Summarize(long[] samples, TimeSpan elapsed)
    {
        Array.Sort(samples);
        var n = samples.Length;
        double ToMs(double ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        var p50 = samples[(int)((n - 1) * 0.50)];
        var p95 = samples[Math.Min(n - 1, (int)Math.Ceiling((n - 1) * 0.95))];
        var max = samples[n - 1];
        var meanTicks = samples.Average();
        var ops = elapsed.TotalSeconds > 0 ? n / elapsed.TotalSeconds : double.PositiveInfinity;

        return new LatencyReport(n, ToMs(p50), ToMs(p95), ToMs(max), ToMs(meanTicks), ops);
    }
}
