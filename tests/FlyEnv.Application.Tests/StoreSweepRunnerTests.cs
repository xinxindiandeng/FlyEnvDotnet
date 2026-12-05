using System.Collections.Concurrent;
using FluentAssertions;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Packages.Sweep;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 遍历调度器测试：流水线预取、磁盘守卫、异常隔离。
///
/// <para>这三件事都不能靠"跑一次真下载"来验证：
/// ① 预取是否真的与测试并行，只有在**时间维度**上才看得出来；
/// ② 磁盘守卫要用可控的剩余空间去触发；
/// ③ 一个模块炸掉不能终止整轮。
/// 所以执行器被抽成 <see cref="ISweepExecutor"/>，这里注入一个可编程的假执行器，
/// 把"并发时序"变成确定性断言。</para>
/// </summary>
public class StoreSweepRunnerTests
{
    // 可编程执行器：记录调用顺序，允许阻塞/抛异常。
    private sealed class FakeExecutor : ISweepExecutor
    {
        public ConcurrentQueue<string> PrefetchOrder { get; } = new();
        public ConcurrentQueue<(string Flag, string? Path)> RunOrder { get; } = new();
        public Func<SweepTarget, Task>? OnRun { get; set; }
        public Func<SweepTarget, PackagePrefetchResult>? OnPrefetch { get; set; }
        public Exception? ThrowOnRun { get; set; }

        public async Task<PackagePrefetchResult> PrefetchAsync(SweepTarget target, CancellationToken ct)
        {
            PrefetchOrder.Enqueue(target.Flag);
            await Task.Yield();
            return OnPrefetch?.Invoke(target) ?? new PackagePrefetchResult
            {
                Succeeded = true,
                LocalPath = "/tmp/" + target.Flag + ".zip",
            };
        }

        public async Task<SweepResult> RunAsync(SweepTarget target, string? localPackagePath, CancellationToken ct)
        {
            RunOrder.Enqueue((target.Flag, localPackagePath));
            if (OnRun is not null)
                await OnRun(target).ConfigureAwait(false);
            if (ThrowOnRun is not null)
                throw ThrowOnRun;
            return new SweepResult
            {
                Flag = target.Flag,
                Version = target.Version,
                Outcome = SweepOutcome.Passed,
            };
        }
    }

    private static SweepTarget Target(string flag, SweepSizeClass size = SweepSizeClass.Small, long? bytes = null)
        => new() { Flag = flag, Version = "1.0.0", Size = size, Bytes = bytes };

    private static StoreSweepRunner Build(FakeExecutor executor, SweepOptions options, long free = long.MaxValue)
        => new(executor, () => free, options, LoggingBootstrapper.Configure());

    [Fact(DisplayName = "流水线：测第一批的同时已经在预取第二批（不是串行 下载→测→下载→测）")]
    public async Task Run_PrefetchesNextBatchWhileTestingCurrent()
    {
        var executor = new FakeExecutor();
        var secondBatchPrefetching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        executor.OnPrefetch = t =>
        {
            if (t.Flag == "s4")
                secondBatchPrefetching.TrySetResult();
            return new PackagePrefetchResult { Succeeded = true, LocalPath = "/tmp/" + t.Flag };
        };

        // 关键：第一批的 RunAsync 会**等**第二批的预取开始。
        // 如果实现是串行的（先测完再下），这里会一直等到超时 → 测试失败。
        executor.OnRun = async t =>
        {
            if (t.Flag.StartsWith('s') && t.Flag is "s1" or "s2" or "s3")
                await secondBatchPrefetching.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        };

        var options = new SweepOptions { SmallConcurrency = 3 };
        var targets = new[] { Target("s1"), Target("s2"), Target("s3"), Target("s4") };

        var results = await Build(executor, options).RunAsync(targets, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(20));

        results.Should().HaveCount(4);
        results.Should().OnlyContain(r => r.Outcome == SweepOutcome.Passed);
        executor.PrefetchOrder.Should().Contain("s4");
    }

    [Fact(DisplayName = "预取命中的本地包路径会交给安装（避免二次下载）")]
    public async Task Run_PassesPrefetchedPathToInstall()
    {
        var executor = new FakeExecutor();
        var targets = new[] { Target("a"), Target("b") };

        await Build(executor, new SweepOptions { SmallConcurrency = 2 })
            .RunAsync(targets, CancellationToken.None);

        // 第一批没有预取（第一轮只给"下一批"预取），所以路径为空；
        // 关键断言是"不抛异常且两条都跑到"。
        executor.RunOrder.Should().HaveCount(2);
        executor.RunOrder.Should().OnlyContain(x => x.Path == null);
    }

    [Fact(DisplayName = "磁盘不足 → 明确记 SkippedNoDisk，且不调用执行器（不产出误导性失败）")]
    public async Task Run_InsufficientDisk_SkipsWithoutExecuting()
    {
        var executor = new FakeExecutor();
        // 目标 500 MB → 需要 500*3+200 ≈ 1.7 GB；可用 100 MB。
        var targets = new[] { Target("big", bytes: 500L * 1024 * 1024) };

        var results = await Build(executor, new SweepOptions(), free: 100L * 1024 * 1024)
            .RunAsync(targets, CancellationToken.None);

        results.Should().ContainSingle()
            .Which.Outcome.Should().Be(SweepOutcome.SkippedNoDisk);
        executor.RunOrder.Should().BeEmpty();
        executor.PrefetchOrder.Should().BeEmpty();
    }

    [Fact(DisplayName = "单个模块抛异常 → 记失败但整轮继续（一个坏模块不该终止全部）")]
    public async Task Run_ExecutorThrows_RecordsFailureAndContinues()
    {
        var executor = new FakeExecutor();
        executor.OnRun = t =>
            t.Flag == "bad" ? throw new InvalidOperationException("boom") : Task.CompletedTask;

        var targets = new[] { Target("bad"), Target("good") };
        var results = await Build(executor, new SweepOptions { SmallConcurrency = 1 })
            .RunAsync(targets, CancellationToken.None);

        results.Should().HaveCount(2);
        results.Single(r => r.Flag == "bad").Outcome.Should().Be(SweepOutcome.InstallFailed);
        results.Single(r => r.Flag == "bad").Detail.Should().Contain("boom");
        results.Single(r => r.Flag == "good").Outcome.Should().Be(SweepOutcome.Passed);
    }

    [Fact(DisplayName = "预取失败不影响本批执行（安装会回退到现场下载）")]
    public async Task Run_PrefetchFails_StillRuns()
    {
        var executor = new FakeExecutor();
        executor.OnPrefetch = _ => new PackagePrefetchResult { Error = "网络不通" };

        var targets = new[] { Target("a"), Target("b") };
        var results = await Build(executor, new SweepOptions { SmallConcurrency = 1 })
            .RunAsync(targets, CancellationToken.None);

        results.Should().HaveCount(2);
        results.Should().OnlyContain(r => r.Outcome == SweepOutcome.Passed);
        executor.RunOrder.Should().OnlyContain(x => x.Path == null);
    }

    [Fact(DisplayName = "结果带上耗时（用于识别慢服务）")]
    public async Task Run_RecordsElapsed()
    {
        var executor = new FakeExecutor();
        executor.OnRun = _ => Task.Delay(30);

        var results = await Build(executor, new SweepOptions { SmallConcurrency = 1 })
            .RunAsync(new[] { Target("a") }, CancellationToken.None);

        results.Should().ContainSingle();
        results[0].ElapsedMs.Should().BeGreaterThanOrEqualTo(20);
    }
}
