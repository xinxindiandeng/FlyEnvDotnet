using FluentAssertions;
using FlyEnv.Application.Packages.Sweep;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 分批规划测试（商店全量遍历）。
///
/// <para>这些断言对应的是用户提的硬约束：<b>小服务 3~4 个一起测、大服务一个一个测</b>。
/// 规划是纯函数，所以"到底会并发几个"可以在这里被钉死——
/// 否则只能靠跑一次真下载去观察，而那种观察在 CI 上既慢又不可重复。</para>
/// </summary>
public class SweepPlannerTests
{
    private static SweepTarget Target(string flag, SweepSizeClass size = SweepSizeClass.Small, long? bytes = null)
        => new() { Flag = flag, Version = "1.0.0", Size = size, Bytes = bytes };

    [Fact(DisplayName = "小服务按并发数切批：7 个小服务 + 并发 3 → 3/3/1 三批")]
    public void Plan_SmallOnly_ChunksByConcurrency()
    {
        var targets = Enumerable.Range(1, 7).Select(i => Target("s" + i)).ToArray();
        var batches = SweepPlanner.Plan(targets, new SweepOptions { SmallConcurrency = 3 });

        batches.Should().HaveCount(3);
        batches.Select(b => b.Count).Should().Equal(3, 3, 1);
        // 顺序必须保持声明顺序（否则报告里同一模块的位置会随并发而漂移）。
        batches.SelectMany(b => b).Select(t => t.Flag).Should().Equal(
            "s1", "s2", "s3", "s4", "s5", "s6", "s7");
    }

    [Fact(DisplayName = "大服务独占一批（无论并发数设多大）")]
    public void Plan_LargeTargets_GetOwnBatch()
    {
        var targets = new[]
        {
            Target("big1", SweepSizeClass.Large),
            Target("big2", SweepSizeClass.Large),
        };
        var batches = SweepPlanner.Plan(targets, new SweepOptions { SmallConcurrency = 4 });

        batches.Should().HaveCount(2);
        batches.Should().OnlyContain(b => b.Count == 1);
    }

    [Fact(DisplayName = "小批次排在大服务之前（先拿到多数服务的结论）")]
    public void Plan_SmallBatchesComeFirst()
    {
        var targets = new[]
        {
            Target("big", SweepSizeClass.Large),
            Target("s1"),
            Target("s2"),
        };
        var batches = SweepPlanner.Plan(targets, new SweepOptions { SmallConcurrency = 4 });

        batches.Should().HaveCount(2);
        batches[0].Select(t => t.Flag).Should().Equal("s1", "s2");
        batches[1].Select(t => t.Flag).Should().Equal("big");
    }

    [Fact(DisplayName = "并发数非法（0/负数）时退化为 1，不产生空批")]
    public void Plan_InvalidConcurrency_FallsBackToOne()
    {
        var targets = new[] { Target("a"), Target("b") };
        var batches = SweepPlanner.Plan(targets, new SweepOptions { SmallConcurrency = 0 });

        batches.Should().HaveCount(2);
        batches.Should().OnlyContain(b => b.Count == 1);
    }

    [Fact(DisplayName = "--only-small / --only-large 各自只跑一半")]
    public void Plan_OnlyFilters_Work()
    {
        var targets = new[]
        {
            Target("s1", SweepSizeClass.Small, 10L * 1024 * 1024),
            Target("s2", SweepSizeClass.Small, 10L * 1024 * 1024),
            Target("big", SweepSizeClass.Large, 100L * 1024 * 1024),
        };

        SweepPlanner.Plan(targets, new SweepOptions { OnlySmall = true })
            .SelectMany(b => b).Select(t => t.Flag).Should().Equal("s1", "s2");
        SweepPlanner.Plan(targets, new SweepOptions { OnlyLarge = true })
            .SelectMany(b => b).Select(t => t.Flag).Should().Equal("big");
    }

    [Fact(DisplayName = "--only-large：体积未知的目标也要串行跑，不得静默漏掉")]
    public void Plan_OnlyLarge_IncludesUnknownSizeSerially()
    {
        var targets = new[]
        {
            Target("knownSmall", SweepSizeClass.Small, 10L * 1024 * 1024),
            Target("unknown", SweepSizeClass.Small, bytes: null),
            Target("big", SweepSizeClass.Large, 100L * 1024 * 1024),
        };

        var batches = SweepPlanner.Plan(targets, new SweepOptions { OnlyLarge = true });

        batches.Should().HaveCount(2);
        batches.Should().OnlyContain(b => b.Count == 1);
        batches.SelectMany(b => b).Select(t => t.Flag).Should().Equal("unknown", "big");
    }

    [Fact(DisplayName = "空输入 → 空计划（不产生空批）")]
    public void Plan_Empty_ReturnsEmpty()
        => SweepPlanner.Plan(Array.Empty<SweepTarget>(), new SweepOptions()).Should().BeEmpty();

    [Theory(DisplayName = "分档：≥ 阈值才算大；体积未知按小处理（宁可多并一个）")]
    [InlineData(100L * 1024 * 1024, SweepSizeClass.Large)]
    [InlineData(80L * 1024 * 1024, SweepSizeClass.Large)]   // 恰好等于阈值 → 大
    [InlineData(79L * 1024 * 1024, SweepSizeClass.Small)]
    [InlineData(0L, SweepSizeClass.Small)]
    [InlineData(null, SweepSizeClass.Small)]
    public void Classify_UsesThreshold(long? bytes, SweepSizeClass expected)
    {
        var target = Target("x", bytes: bytes);
        SweepPlanner.Classify(target, 80L * 1024 * 1024).Should().Be(expected);
    }

    // ---------------- 门禁判据：什么才算"缺陷" ----------------

    [Theory(DisplayName = "IsDefect：只有装了起不来/起了探不到才算缺陷；无版本与磁盘不足属于没测到")]
    [InlineData(SweepOutcome.InstallFailed, true)]
    [InlineData(SweepOutcome.StartFailed, true)]
    [InlineData(SweepOutcome.ProbeFailed, true)]
    [InlineData(SweepOutcome.Passed, false)]
    [InlineData(SweepOutcome.NoVersion, false)]      // 只发 Linux 的包在 Windows 上查不到版本：正常
    [InlineData(SweepOutcome.SkippedNoDisk, false)]  // 磁盘不足：没测到，不是测坏了
    [InlineData(SweepOutcome.Canceled, false)]
    public void IsDefect_SeparatesDefectsFromUncovered(SweepOutcome outcome, bool expected)
        => new SweepResult { Outcome = outcome }.IsDefect.Should().Be(expected);
}
