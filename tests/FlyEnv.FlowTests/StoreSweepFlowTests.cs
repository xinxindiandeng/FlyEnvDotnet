using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages.Sweep;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.FlowTests;

/// <summary>
/// 全流程⑥：商店全量遍历（分批并发 + 预取 + 磁盘守卫 + 清理）。
///
/// <para>与 <c>AppStoreFlowTests</c> 的区别：那条验的是"单个包能装能卸"，
/// 这条验的是**遍历器**——批内并发、测完拆产物、工具型不启动、没版本要如实报告。
/// 用真 <see cref="ServiceSweepExecutor"/>（真下载/真解压/真起进程/真探端口），
/// 只把网络对端换成 <see cref="MiniHttpServer"/>。</para>
///
/// <para>为什么"并发"要用轮询端口来证：报告里写"并发 3"是**声明**，
/// 不是事实。只有观测到"同一时刻有三个端口在应答"才是事实。
/// 所以这里起一个 50ms 的采样器，记录任一时刻同时有应答的端口数。</para>
/// </summary>
public class StoreSweepFlowTests
{
    private static SweepOptions Options(bool keep = false, int liveness = 3) => new()
    {
        SmallConcurrency = 3,
        LargeThresholdBytes = 80L * 1024 * 1024,
        DiskBudgetBytes = 5L * 1024 * 1024 * 1024,
        LivenessSeconds = liveness,
        KeepArtifacts = keep,
    };

    private static ServiceSweepExecutor Executor(FlowWorkspace fx, SweepOptions options)
        => new(fx.Packages.Manager, fx.Lifecycle, fx.Profiles, fx.Packages.Platform, options,
            LoggingBootstrapper.Configure());

    [Fact(DisplayName = "遍历：3 个小服务并发跑完（同一时刻三个端口都在应答）→ 全部 PASS + 产物清理干净")]
    public async Task Sweep_ThreeSmallServices_RunConcurrentlyAndCleanUp()
    {
        await using var fx = new FlowWorkspace();
        var flags = new[] { new ModuleFlag("hb1"), new ModuleFlag("hb2"), new ModuleFlag("hb3") };
        var ports = new int[3];

        for (var i = 0; i < flags.Length; i++)
        {
            ports[i] = FlowWorkspace.FreePort();
            fx.WriteProfile(flags[i], ports[i]);
        }
        await fx.LoadProfilesAsync(CancellationToken.None);

        var zip = FlowWorkspace.BuildFixtureZip("1.0.0");
        await using var server = new MiniHttpServer(zip);
        var targets = new List<SweepTarget>();
        foreach (var flag in flags)
        {
            var item = fx.RegisterVersion(flag, "1.0.0", server.Url("/hb-1.0.0.zip"));
            targets.Add(new SweepTarget
            {
                Flag = flag.Name, Version = "1.0.0", Url = item.Url, Item = item, IsService = true,
            });
        }

        // 并发采样：记录"同一时刻有几个端口在应答"的峰值。
        var maxSimultaneous = 0;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var live = ports.Count(p => FlowWorkspace.PortAnswers(p));
                if (live > maxSimultaneous)
                    maxSimultaneous = live;
                try { await Task.Delay(50, stop.Token); }
                catch (OperationCanceledException) { break; }
            }
        });

        IReadOnlyList<SweepResult> results;
        using (var executor = Executor(fx, Options()))
        {
            var runner = new StoreSweepRunner(
                executor, () => long.MaxValue, Options(), LoggingBootstrapper.Configure());
            results = await runner.RunAsync(targets, CancellationToken.None);
        }
        stop.Cancel();
        await sampler;

        results.Should().HaveCount(3);
        results.Should().OnlyContain(r => r.Outcome == SweepOutcome.Passed,
            string.Join("; ", results.Select(r => r.Flag + "=" + r.Outcome + ":" + r.Detail)));

        // 真并发：峰值必须是 3（若实现退化成串行，这里会是 1）。
        maxSimultaneous.Should().Be(3, "三个小服务应当同批并发运行");

        // 清理：解压目录与索引条目都不该留下（否则跑几十个服务必然撑爆 runner 磁盘）。
        foreach (var flag in flags)
        {
            Directory.Exists(fx.ExtractDir(flag, "1.0.0")).Should().BeFalse($"{flag} 的产物应被清理");
            (await fx.Packages.Manager.ListAsync(flag, CancellationToken.None)).Should().BeEmpty();
        }
    }

    [Fact(DisplayName = "遍历：KeepArtifacts 时保留产物，且心跳文件证明服务真的跑过")]
    public async Task Sweep_KeepArtifacts_LeavesEvidenceOfRealRun()
    {
        await using var fx = new FlowWorkspace();
        var flag = new ModuleFlag("hbkeep");
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(flag, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        var zip = FlowWorkspace.BuildFixtureZip("1.0.0");
        await using var server = new MiniHttpServer(zip);
        var item = fx.RegisterVersion(flag, "1.0.0", server.Url("/hb-1.0.0.zip"));

        var options = Options(keep: true);
        using var executor = Executor(fx, options);
        var runner = new StoreSweepRunner(executor, () => long.MaxValue, options, LoggingBootstrapper.Configure());

        var results = await runner.RunAsync(
            [new SweepTarget { Flag = flag.Name, Version = "1.0.0", Url = item.Url, Item = item }],
            CancellationToken.None);

        results.Should().ContainSingle().Which.Outcome.Should().Be(SweepOutcome.Passed);

        var dir = fx.ExtractDir(flag, "1.0.0");
        Directory.Exists(dir).Should().BeTrue("KeepArtifacts=true 时不应删除产物");

        // 心跳行数 ≥ 2 证明"进程真的被启动并持续跑过"，而不是"启动一下就报成功"。
        var heartbeat = Path.Combine(dir, "heartbeat.txt");
        File.Exists(heartbeat).Should().BeTrue();
        FlowWorkspace.HeartbeatLines(heartbeat).Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact(DisplayName = "遍历：源里没有版本的模块 → NoVersion（如实报告，不静默跳过）")]
    public async Task Sweep_NoVersion_ReportsNoVersion()
    {
        await using var fx = new FlowWorkspace();
        var flag = new ModuleFlag("hbnoversion");
        fx.WriteProfile(flag);
        await fx.LoadProfilesAsync(CancellationToken.None);

        var options = Options();
        using var executor = Executor(fx, options);
        var runner = new StoreSweepRunner(executor, () => long.MaxValue, options, LoggingBootstrapper.Configure());

        var results = await runner.RunAsync([new SweepTarget { Flag = flag.Name }], CancellationToken.None);

        results.Should().ContainSingle().Which.Outcome.Should().Be(SweepOutcome.NoVersion);
    }

    [Fact(DisplayName = "遍历：工具型模块只验证下载+解压，不启动（避免假失败）")]
    public async Task Sweep_ToolModule_InstallOnly()
    {
        await using var fx = new FlowWorkspace();
        var flag = new ModuleFlag("hbtool");
        fx.WriteProfile(flag);
        await fx.LoadProfilesAsync(CancellationToken.None);

        var zip = FlowWorkspace.BuildFixtureZip("1.0.0");
        await using var server = new MiniHttpServer(zip);
        var item = fx.RegisterVersion(flag, "1.0.0", server.Url("/hb-1.0.0.zip"));

        var options = Options();
        using var executor = Executor(fx, options);
        var runner = new StoreSweepRunner(executor, () => long.MaxValue, options, LoggingBootstrapper.Configure());

        var results = await runner.RunAsync(
            [new SweepTarget { Flag = flag.Name, Version = "1.0.0", Url = item.Url, Item = item, IsService = false }],
            CancellationToken.None);

        var result = results.Should().ContainSingle().Subject;
        result.Outcome.Should().Be(SweepOutcome.Passed);
        result.Detail.Should().Contain("工具型");
        // 没启动过 → 没有运行态登记。
        fx.Lifecycle.GetRuntimeState(flag).Should().BeNull();
    }

    [Fact(DisplayName = "遍历：磁盘不足 → SkippedNoDisk，且一个包都不下载（不产出误导性失败）")]
    public async Task Sweep_DiskGuard_SkipsWithoutDownloading()
    {
        await using var fx = new FlowWorkspace();
        var flag = new ModuleFlag("hbskip");
        fx.WriteProfile(flag);
        await fx.LoadProfilesAsync(CancellationToken.None);

        var zip = FlowWorkspace.BuildFixtureZip("1.0.0");
        await using var server = new MiniHttpServer(zip);
        var item = fx.RegisterVersion(flag, "1.0.0", server.Url("/hb-1.0.0.zip"));

        var options = Options();
        using var executor = Executor(fx, options);
        // 目标 500MB → 需要 1.7GB；可用只给 1MB。
        var runner = new StoreSweepRunner(
            executor, () => 1024 * 1024, options, LoggingBootstrapper.Configure());

        var results = await runner.RunAsync(
            [new SweepTarget { Flag = flag.Name, Version = "1.0.0", Url = item.Url, Item = item, Bytes = 500L * 1024 * 1024 }],
            CancellationToken.None);

        results.Should().ContainSingle().Which.Outcome.Should().Be(SweepOutcome.SkippedNoDisk);
        server.Requests.Should().BeEmpty("磁盘不足时不该发起下载");
    }

    [Fact(DisplayName = "遍历：两个模块共用同一个包 URL（同名文件）→ 串行也不冲突")]
    public async Task Sweep_SameUrlAcrossModules_NoFileCollision()
    {
        // 这条来自一次**真实踩坑**：预取下一个包时，如果文件名只取 URL 最后一段，
        // 预取与安装会抢同一个 `.part`（FileShare.None），报
        // "The process cannot access the file ... because it is being used by another process"。
        // 修复是把 URL 的短哈希拼进文件名（见 DownloadService.DeriveFileName 注释）。
        // 这里用"串行"跑（并发 1），正是当初触发冲突的形态。
        await using var fx = new FlowWorkspace();
        var first = new ModuleFlag("hbsame1");
        var second = new ModuleFlag("hbsame2");
        fx.WriteProfile(first);
        fx.WriteProfile(second);
        await fx.LoadProfilesAsync(CancellationToken.None);

        var zip = FlowWorkspace.BuildFixtureZip("1.0.0");
        await using var server = new MiniHttpServer(zip);
        var url = server.Url("/hb-1.0.0.zip");
        var itemA = fx.RegisterVersion(first, "1.0.0", url);
        var itemB = fx.RegisterVersion(second, "1.0.0", url);

        var options = Options() with { SmallConcurrency = 1 };
        using var executor = Executor(fx, options);
        var runner = new StoreSweepRunner(executor, () => long.MaxValue, options, LoggingBootstrapper.Configure());

        var results = await runner.RunAsync(
        [
            new SweepTarget { Flag = first.Name, Version = "1.0.0", Url = url, Item = itemA },
            new SweepTarget { Flag = second.Name, Version = "1.0.0", Url = url, Item = itemB },
        ], CancellationToken.None);

        results.Should().HaveCount(2);
        results.Should().OnlyContain(r => r.Outcome == SweepOutcome.Passed,
            string.Join("; ", results.Select(r => r.Flag + "=" + r.Outcome + ":" + r.Detail)));
    }

    [Fact(DisplayName = "遍历：一个模块失败不终止整轮（后续模块照常跑完）")]    public async Task Sweep_OneFailure_DoesNotAbortRun()
    {
        await using var fx = new FlowWorkspace();
        var good = new ModuleFlag("hbgood");
        var bad = new ModuleFlag("hbbad");
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(good, port);
        fx.WriteProfile(bad);
        await fx.LoadProfilesAsync(CancellationToken.None);

        var zip = FlowWorkspace.BuildFixtureZip("1.0.0");
        await using var server = new MiniHttpServer(zip);
        var goodItem = fx.RegisterVersion(good, "1.0.0", server.Url("/hb-1.0.0.zip"));
        // bad 指向一个**没人监听**的端口 → 连接被拒，安装必然失败。
        // 不能用 MiniHttpServer 的不存在路径：它按"请求到达就吐 zip"实现，不认路径，
        // 那样 404 根本不会发生（这条用例初版就是这么写错的，结果 bad 报成了 Passed）。
        var deadPort = FlowWorkspace.FreePort();
        var badItem = fx.RegisterVersion(
            bad, "1.0.0", string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{deadPort}/hb-1.0.0.zip"));

        var options = Options();
        using var executor = Executor(fx, options);
        var runner = new StoreSweepRunner(executor, () => long.MaxValue, options, LoggingBootstrapper.Configure());

        var results = await runner.RunAsync(
        [
            new SweepTarget { Flag = bad.Name, Version = "1.0.0", Url = badItem.Url, Item = badItem },
            new SweepTarget { Flag = good.Name, Version = "1.0.0", Url = goodItem.Url, Item = goodItem },
        ], CancellationToken.None);

        results.Should().HaveCount(2);
        results.Single(r => r.Flag == "hbbad").Outcome.Should().Be(SweepOutcome.InstallFailed);
        results.Single(r => r.Flag == "hbgood").Outcome.Should().Be(SweepOutcome.Passed);
    }
}
