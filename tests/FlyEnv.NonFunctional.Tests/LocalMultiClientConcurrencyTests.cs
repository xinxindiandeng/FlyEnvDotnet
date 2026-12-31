using System.Diagnostics;
using System.Globalization;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Sites;

namespace FlyEnv.NonFunctional.Tests;

/// <summary>
/// 本地多实例/多用户并发审计：真正拉起多个 OS 进程共享同一本地资源（锁 / 运行态 / 站点库），
/// 验证跨进程互斥、并发读写不损坏、不丢更新，以及不同 runpath 之间互不干扰。
///
/// <para>为什么用多进程而不是多任务：GUI 与 CLI 并存时是两个进程，各自有独立的
/// SemaphoreSlim / 内存状态；进程内测试全绿也证明不了跨进程安全。CI 上无法创建多个
/// OS 用户，这里把「多用户」建模为「多个独立客户端进程共享同一本地运行目录」——
/// 这正是同机多用户场景下会发生的并发形态（共享 runpath 与临时目录锁文件）。</para>
/// </summary>
[Collection(AuditCollection.Name)]
public sealed class LocalMultiClientConcurrencyTests
{
    private const string Category = "本地多用户并发";

    [Fact(DisplayName = "本地多用户并发：3 个进程争同一把 GlobalFileLock → 严格串行（ENTER/EXIT 交替）")]
    public async Task CrossProcess_GlobalFileLock_SerializesClients()
    {
        var root = TestWorkspace.CreateRoot("multi-lock");
        var lockName = "flyenv-nf-multi-" + Guid.NewGuid().ToString("N");
        try
        {
            const int processes = 3;
            const int holdMs = 300;
            var logPath = Path.Combine(root, "events.log");
            var sw = Stopwatch.StartNew();
            var results = await RunManyAsync(Enumerable.Range(0, processes)
                .Select(_ => new[] { "lock", lockName, holdMs.ToString(CultureInfo.InvariantCulture), logPath })
                .ToArray());
            sw.Stop();

            foreach (var result in results)
                result.ExitCode.Should().Be(0, $"锁夹具应成功退出；stderr={result.StdErr}");

            var events = (await File.ReadAllLinesAsync(logPath))
                .Where(line => line.Length > 0)
                .Select(line => line.Split(' '))
                .Select(parts => (Kind: parts[0], Ticks: long.Parse(parts[2], CultureInfo.InvariantCulture)))
                .OrderBy(e => e.Ticks)
                .ToList();

            events.Should().HaveCount(processes * 2, "每个进程应写一条 ENTER 与一条 EXIT");
            var kinds = string.Join(',', events.Select(e => e.Kind));
            kinds.Should().Be("ENTER,EXIT,ENTER,EXIT,ENTER,EXIT", "跨进程锁必须严格串行：任意两条临界区不能重叠");

            var elapsedMs = sw.Elapsed.TotalMilliseconds;
            elapsedMs.Should().BeGreaterThanOrEqualTo(processes * holdMs * 0.8,
                "3 个进程各持锁 300ms，总耗时至少应接近 900ms（串行）");
            AuditMetrics.Record(Category, nameof(CrossProcess_GlobalFileLock_SerializesClients),
                "max_concurrent_holders", 1, "processes", 1, detail: $"processes={processes} hold_ms={holdMs}");
            AuditMetrics.Record(Category, nameof(CrossProcess_GlobalFileLock_SerializesClients),
                "serialized_elapsed_ms", elapsedMs, "ms", 30000,
                detail: $"events={kinds}");
        }
        finally
        {
            TryDeleteLockFile(lockName);
            TestWorkspace.TryDelete(root);
        }
    }

    [Fact(DisplayName = "本地多用户并发：4 个进程同时保存同一 flag 的运行态 → 全部成功、无半截快照、无 .tmp 残留")]
    public async Task CrossProcess_RuntimeStore_SameFlagConcurrentSaves_NoCorruption()
    {
        var runPath = TestWorkspace.CreateRoot("multi-runtime");
        try
        {
            const int processes = 4;
            const int iterations = 15;
            var results = await RunManyAsync(Enumerable.Range(0, processes)
                .Select(_ => new[] { "runtime", runPath, "nginx", iterations.ToString(CultureInfo.InvariantCulture) })
                .ToArray());

            foreach (var result in results)
                result.ExitCode.Should().Be(0, $"运行态夹具应成功退出（读到不完整快照会返回 1）；stderr={result.StdErr}");

            var store = new RuntimeStore(new PathConfiguration(runPath));
            var all = await store.LoadAllAsync(CancellationToken.None);
            all.Should().ContainSingle("同一 flag 只有一个运行态文件");
            all[0].Flag.Name.Should().Be("nginx");
            all[0].Version.Should().StartWith("1.0.");
            all[0].Pid.Should().BeGreaterThan(0);

            var runtimeDir = Path.Combine(runPath, "runtime");
            Directory.GetFiles(runtimeDir, "*.tmp").Should().BeEmpty("并发保存结束后不应残留任何临时文件");

            AuditMetrics.Record(Category, nameof(CrossProcess_RuntimeStore_SameFlagConcurrentSaves_NoCorruption),
                "concurrent_processes", processes, "processes", processes, higherIsBetter: true,
                detail: $"saves={processes * iterations} final_version={all[0].Version}");
        }
        finally
        {
            TestWorkspace.TryDelete(runPath);
        }
    }

    [Fact(DisplayName = "本地多用户并发：4 个进程并发写同一站点库 → 20 个站点一个不丢")]
    public async Task CrossProcess_SiteStore_ConcurrentSaves_NoLostUpdates()
    {
        var root = TestWorkspace.CreateRoot("multi-site");
        var storePath = Path.Combine(root, "sites.json");
        try
        {
            const int processes = 4;
            const int perProcess = 5;
            var results = await RunManyAsync(Enumerable.Range(0, processes)
                .Select(p => new[] { "site", storePath, "p" + p, perProcess.ToString(CultureInfo.InvariantCulture) })
                .ToArray());

            foreach (var result in results)
                result.ExitCode.Should().Be(0, $"站点夹具应成功退出；stderr={result.StdErr}");

            var store = new SiteStore(storePath);
            var names = store.List().Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            names.Should().HaveCount(processes * perProcess,
                "跨进程『读-改-写』必须串行，否则后写者会覆盖前者新增的站点");
            for (var p = 0; p < processes; p++)
            {
                for (var i = 0; i < perProcess; i++)
                    names.Should().Contain("p" + p + "-" + i + ".test");
            }

            AuditMetrics.Record(Category, nameof(CrossProcess_SiteStore_ConcurrentSaves_NoLostUpdates),
                "persisted_sites", names.Count, "sites", processes * perProcess, higherIsBetter: true,
                detail: $"processes={processes} per_process={perProcess}");
        }
        finally
        {
            TestWorkspace.TryDelete(root);
            TryDeleteStoreLockFile(storePath);
        }
    }

    [Fact(DisplayName = "本地多用户并发：两个不同 runpath 各自并发写站点库 → 互不干扰、各自完整")]
    public async Task CrossProcess_DifferentRunPaths_AreIsolated()
    {
        var root = TestWorkspace.CreateRoot("multi-isolated");
        var storeA = Path.Combine(root, "a", "sites.json");
        var storeB = Path.Combine(root, "b", "sites.json");
        Directory.CreateDirectory(Path.GetDirectoryName(storeA)!);
        Directory.CreateDirectory(Path.GetDirectoryName(storeB)!);
        try
        {
            var results = await RunManyAsync(new[]
            {
                new[] { "site", storeA, "a0", "4" },
                new[] { "site", storeA, "a1", "4" },
                new[] { "site", storeB, "b0", "4" },
                new[] { "site", storeB, "b1", "4" },
            });

            foreach (var result in results)
                result.ExitCode.Should().Be(0, $"站点夹具应成功退出；stderr={result.StdErr}");

            var namesA = new SiteStore(storeA).List().Select(s => s.Name).ToList();
            var namesB = new SiteStore(storeB).List().Select(s => s.Name).ToList();

            namesA.Should().HaveCount(8, "runpath A 的 8 个站点应完整");
            namesB.Should().HaveCount(8, "runpath B 的 8 个站点应完整");
            namesA.Should().OnlyContain(n => n.StartsWith("a", StringComparison.Ordinal), "A 的库不能混入 B 的站点");
            namesB.Should().OnlyContain(n => n.StartsWith("b", StringComparison.Ordinal), "B 的库不能混入 A 的站点");

            AuditMetrics.Record(Category, nameof(CrossProcess_DifferentRunPaths_AreIsolated),
                "sites_in_store_a", namesA.Count, "sites", 8, higherIsBetter: true,
                detail: $"store_a={namesA.Count} store_b={namesB.Count}");
        }
        finally
        {
            TestWorkspace.TryDelete(root);
            TryDeleteStoreLockFile(storeA);
            TryDeleteStoreLockFile(storeB);
        }
    }

    private static string FixturePath()
    {
        foreach (var name in new[] { "FlyEnv.ConcurrencyFixture.exe", "FlyEnv.ConcurrencyFixture" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            if (File.Exists(path))
                return path;
        }

        throw new FileNotFoundException(
            "找不到并发夹具 FlyEnv.ConcurrencyFixture——请确认 tests/FlyEnv.ConcurrencyFixture 已构建并复制到输出目录");
    }

    private static Process StartFixture(string[] args)
    {
        var psi = new ProcessStartInfo(FixturePath())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        return Process.Start(psi) ?? throw new InvalidOperationException("无法启动并发夹具：" + string.Join(' ', args));
    }

    // 先把所有进程都拉起来再等：否则变成"顺序执行"，测不到真正的并发竞争。
    private static async Task<List<(int ExitCode, string StdErr)>> RunManyAsync(IReadOnlyList<string[]> invocations)
    {
        var running = invocations
            .Select(args => (Process: StartFixture(args), What: string.Join(' ', args)))
            .ToList();

        var waits = running.Select(async item =>
        {
            var stdoutTask = item.Process.StandardOutput.ReadToEndAsync();
            var stderrTask = item.Process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try
            {
                await item.Process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { item.Process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* 已退出 */ }
                throw new TimeoutException("并发夹具超时：" + item.What);
            }

            _ = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var exitCode = item.Process.ExitCode;
            item.Process.Dispose();
            return (exitCode, stderr);
        }).ToArray();

        return (await Task.WhenAll(waits).ConfigureAwait(false)).ToList();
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

    private static void TryDeleteStoreLockFile(string storePath)
    {
        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(storePath))));
        TryDeleteLockFile("site-store-" + hash);
    }
}
