using System.Collections.Concurrent;
using System.Text.Json;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Sites;
using Serilog;

namespace FlyEnv.NonFunctional.Tests;

/// <summary>
/// 并发隔离审计：同键互斥、异键并行、运行态并发写不产生半截快照、站点库不丢更新、
/// 事件广播不丢不重、后台任务登记并发取消不泄漏、进程内全局锁串行、有界尾巴并发读写不损坏。
/// </summary>
[Collection(AuditCollection.Name)]
public sealed class ConcurrencyTests
{
    private const string Category = "并发";

    [Fact(DisplayName = "并发：KeyedLock 64 任务 × 8 轮争同一键 → 最大并发恒为 1、无丢失")]
    public async Task KeyedLock_HighContention_ExactMutualExclusion()
    {
        var keyed = new KeyedLock();
        var current = 0;
        var max = 0;
        var completed = 0;
        const int workers = 64;
        const int rounds = 8;

        var tasks = Enumerable.Range(0, workers).Select(async _ =>
        {
            for (var r = 0; r < rounds; r++)
            {
                using var lease = await keyed.AcquireAsync("hot", CancellationToken.None);
                var now = Interlocked.Increment(ref current);
                UpdateMax(ref max, now);
                await Task.Yield();
                Interlocked.Increment(ref completed);
                Interlocked.Decrement(ref current);
            }
        }).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60));

        Volatile.Read(ref max).Should().Be(1);
        Volatile.Read(ref completed).Should().Be(workers * rounds);
        AuditMetrics.Record(Category, nameof(KeyedLock_HighContention_ExactMutualExclusion),
            "max_concurrent_in_critical_section", Volatile.Read(ref max), "tasks", 1,
            detail: $"workers={workers} rounds={rounds} completed={completed}");
    }

    [Fact(DisplayName = "并发：KeyedLock 64 个不同键全部同时进入临界区（不互相阻塞）")]
    public async Task KeyedLock_DistinctKeys_NoCrossBlocking()
    {
        var keyed = new KeyedLock();
        const int keys = 64;
        var entered = 0;
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, keys).Select(async i =>
        {
            using var lease = await keyed.AcquireAsync("k-" + i, CancellationToken.None);
            if (Interlocked.Increment(ref entered) == keys)
                allEntered.TrySetResult();
            await allEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }).ToArray();

        await allEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAll(tasks);

        AuditMetrics.Record(Category, nameof(KeyedLock_DistinctKeys_NoCrossBlocking),
            "concurrent_distinct_keys", keys, "keys", keys, higherIsBetter: true);
    }

    [Fact(DisplayName = "并发：运行态同一 flag 8 写者 × 15 次 + 并发读 → 永远读到完整单条快照")]
    public async Task RuntimeStore_ConcurrentSameFlag_AlwaysValidSnapshot()
    {
        var root = TestWorkspace.CreateRoot("conc-runtime");
        try
        {
            var store = new RuntimeStore(new PathConfiguration(root));
            await store.SaveAsync(Entry("1.0.0", 2000, root), CancellationToken.None);

            var violations = new ConcurrentBag<string>();
            using var stop = new CancellationTokenSource();
            var reader = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        var all = await store.LoadAllAsync(CancellationToken.None);
                        if (all.Count != 1)
                            violations.Add($"count={all.Count}");
                        else if (string.IsNullOrEmpty(all[0].Version) || all[0].Pid <= 0)
                            violations.Add($"bad entry version={all[0].Version} pid={all[0].Pid}");
                    }
                    catch (Exception ex) when (ex is IOException or JsonException)
                    {
                        violations.Add("read failed: " + ex.Message);
                    }

                    await Task.Delay(2);
                }
            });

            var writers = Enumerable.Range(0, 8).Select(w => Task.Run(async () =>
            {
                for (var i = 0; i < 15; i++)
                {
                    await store.SaveAsync(Entry("1.0." + (w * 100 + i), 2000 + w, root), CancellationToken.None);
                    await Task.Delay(1);
                }
            })).ToArray();

            try
            {
                await Task.WhenAll(writers).WaitAsync(TimeSpan.FromSeconds(60));
            }
            finally
            {
                stop.Cancel();
                await reader;
            }

            violations.Should().BeEmpty("同一 flag 的并发保存必须原子替换，读侧不能看到缺失/半截快照");
            Directory.GetFiles(Path.Combine(root, "runtime"), "*.tmp").Should().BeEmpty("保存完成后不应残留临时文件");
            var final = await store.LoadAllAsync(CancellationToken.None);
            final.Should().ContainSingle();

            AuditMetrics.Record(Category, nameof(RuntimeStore_ConcurrentSameFlag_AlwaysValidSnapshot),
                "concurrent_writers", 8, "writers", 8, higherIsBetter: true,
                detail: $"saves=120 violations={violations.Count}");
        }
        finally
        {
            TestWorkspace.TryDelete(root);
        }
    }

    [Fact(DisplayName = "并发：站点库 16 个并发写入 → 16 个站点一个不少")]
    public async Task SiteStore_ConcurrentSaves_InProcess_NoLostSites()
    {
        var root = TestWorkspace.CreateRoot("conc-sites");
        try
        {
            var storePath = Path.Combine(root, "sites.json");
            var store = new SiteStore(storePath);
            const int count = 16;

            var tasks = Enumerable.Range(0, count).Select(i => Task.Run(async () =>
            {
                await store.SaveAsync(new SiteSpec
                {
                    Name = "site-" + i + ".test",
                    Root = Path.Combine(root, "www", "site-" + i),
                }, CancellationToken.None);
            })).ToArray();

            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60));

            var names = store.List().Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            names.Should().HaveCount(count, "并发保存不能互相覆盖导致站点丢失");
            for (var i = 0; i < count; i++)
                names.Should().Contain("site-" + i + ".test");

            AuditMetrics.Record(Category, nameof(SiteStore_ConcurrentSaves_InProcess_NoLostSites),
                "persisted_sites", names.Count, "sites", count, higherIsBetter: true, detail: $"expected={count}");
        }
        finally
        {
            TestWorkspace.TryDelete(root);
            TryDeleteStoreLockFile(Path.Combine(root, "sites.json"));
        }
    }

    [Fact(DisplayName = "并发：事件广播 4 订阅者 × 500 事件 → 每个订阅者都收到全部 500 条")]
    public async Task EventBus_MultipleSubscribers_AllReceiveEveryEvent()
    {
        var logger = new LoggerConfiguration().MinimumLevel.Fatal().CreateLogger();
        var registry = new BackgroundTaskRegistry();
        var bus = new EventBus(logger, registry);
        const int subscribers = 4;
        const int events = 500;
        var received = new int[subscribers];
        var done = Enumerable.Range(0, subscribers)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var subs = Enumerable.Range(0, subscribers).Select(s => bus.Subscribe<ConfigChanged>((_, _) =>
        {
            if (Interlocked.Increment(ref received[s]) == events)
                done[s].TrySetResult();
            return Task.CompletedTask;
        })).ToArray();

        try
        {
            for (ulong v = 1; v <= events; v++)
                await bus.PublishAsync(new ConfigChanged { Scope = "broadcast", Version = v }, CancellationToken.None);

            await Task.WhenAll(done.Select(d => d.Task)).WaitAsync(TimeSpan.FromSeconds(10));

            received.Should().OnlyContain(n => n == events, "广播语义：每个订阅者都收到全部事件");
            AuditMetrics.Record(Category, nameof(EventBus_MultipleSubscribers_AllReceiveEveryEvent),
                "delivered_per_subscriber", events, "events", events, higherIsBetter: true,
                detail: $"subscribers={subscribers}");
        }
        finally
        {
            foreach (var sub in subs)
                sub.Dispose();
            await registry.WaitAllAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact(DisplayName = "并发：后台任务登记边注册边 CancelAll → 任务全部结束、ActiveCount 归零")]
    public async Task BackgroundTaskRegistry_ConcurrentRegisterAndCancel_NoLeak()
    {
        var registry = new BackgroundTaskRegistry();
        var tasks = Enumerable.Range(0, 200).Select(_ => registry.RunTrackedAsync(async ct =>
        {
            await Task.Delay(20, ct);
        })).ToArray();

        var cancel = registry.CancelAllAsync();
        await Task.WhenAll(tasks.Select(async t =>
        {
            try { await t; }
            catch (OperationCanceledException) { }
        })).WaitAsync(TimeSpan.FromSeconds(15));
        await cancel;
        await registry.WaitAllAsync(TimeSpan.FromSeconds(5));

        registry.ActiveCount.Should().Be(0, "取消与完成路径都必须移除登记记录");
        AuditMetrics.Record(Category, nameof(BackgroundTaskRegistry_ConcurrentRegisterAndCancel_NoLeak),
            "active_after_cancel", registry.ActiveCount, "tasks", 0, detail: "registered=200");
    }

    [Fact(DisplayName = "并发：GlobalFileLock 12 个任务争同一把锁 → 临界区最大并发为 1")]
    public async Task GlobalFileLock_ConcurrentAcquire_Serializes()
    {
        var fileLock = new GlobalFileLock();
        var name = "flyenv-nf-conc-" + Guid.NewGuid().ToString("N");
        var current = 0;
        var max = 0;
        const int workers = 12;

        var tasks = Enumerable.Range(0, workers).Select(async _ =>
        {
            using var lease = await fileLock.AcquireAsync(name, CancellationToken.None);
            var now = Interlocked.Increment(ref current);
            UpdateMax(ref max, now);
            await Task.Delay(2);
            Interlocked.Decrement(ref current);
        }).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));

        Volatile.Read(ref max).Should().Be(1, "跨进程锁在进程内同样必须互斥");
        AuditMetrics.Record(Category, nameof(GlobalFileLock_ConcurrentAcquire_Serializes),
            "max_concurrent_holders", Volatile.Read(ref max), "tasks", 1, detail: $"workers={workers}");
        TryDeleteLockFile(name);
    }

    [Fact(DisplayName = "并发：有界尾巴 4 写者 + 2 读者并发 → 不抛异常、长度不越界")]
    public async Task BoundedTextTail_ConcurrentAppendAndRead_NoCorruption()
    {
        const int capacity = 4096;
        var tail = new BoundedTextTail(capacity);
        var chunk = new string('q', 128);
        var reads = 0;
        var writeDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var readers = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            // 至少读一次再判断写入是否结束：否则写入先跑完时读者一次都没读，断言会白捡绿。
            while (true)
            {
                var text = tail.Read();
                if (text.Length > capacity * 2)
                    throw new InvalidOperationException($"长度越界：{text.Length}");
                Interlocked.Increment(ref reads);
                if (writeDone.Task.IsCompleted)
                    break;
                await Task.Yield();
            }
        })).ToArray();

        var writers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 400; i++)
                tail.Append(chunk);
        })).ToArray();

        await Task.WhenAll(writers).WaitAsync(TimeSpan.FromSeconds(30));
        writeDone.TrySetResult();
        await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(30));

        var final = tail.Read().Length;
        final.Should().BeGreaterThan(0).And.BeLessThanOrEqualTo(capacity * 2);
        Volatile.Read(ref reads).Should().BeGreaterThan(0);
        AuditMetrics.Record(Category, nameof(BoundedTextTail_ConcurrentAppendAndRead_NoCorruption),
            "final_length", final, "chars", capacity * 2, detail: $"reads={reads} appends=1600");
    }

    private static ServiceRuntimeEntry Entry(string version, int pid, string root) => new()
    {
        Flag = new ModuleFlag("nginx"),
        Version = version,
        Pid = pid,
        State = ServiceRunState.Running,
        StartedAt = DateTimeOffset.UtcNow,
        InstallPath = Path.Combine(root, "modules", "nginx", version),
        Ports = new[] { 8080 },
    };

    private static void UpdateMax(ref int target, int value)
    {
        int old;
        while ((old = Volatile.Read(ref target)) < value)
        {
            if (Interlocked.CompareExchange(ref target, value, old) == old)
                break;
        }
    }

    private static void TryDeleteLockFile(string name)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), $"flyenv-{Environment.UserName}-{name}.lock");
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // 清理失败无害。
        }
    }

    // SiteStore 的跨进程锁名是「site-store-<sha256(绝对路径)>」，测试清理时按同一公式删锁文件，
    // 避免每跑一次测试就在临时目录留下一个锁文件。
    private static void TryDeleteStoreLockFile(string storePath)
    {
        try
        {
            var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(storePath))));
            TryDeleteLockFile("site-store-" + hash);
        }
        catch (IOException)
        {
            // 同上。
        }
    }
}
