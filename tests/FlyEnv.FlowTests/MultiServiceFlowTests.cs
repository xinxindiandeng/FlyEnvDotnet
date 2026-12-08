using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.FlowTests;

/// <summary>
/// 全流程⑤：多服务启动联调（并发启动、互不干扰、独立停止、单飞仲裁）。
///
/// "联调"要证明的是**隔离性**而不是"能同时起三个"：
/// 三个服务各有独立 PID、独立端口、独立心跳；对其中一个暂停/停止，
/// 另外两个必须照常应答——否则它们其实是共享了某个全局状态（端口、锁、进程树）。
/// </summary>
public class MultiServiceFlowTests
{
    private const string Version = "1.0.0";

    [Fact(DisplayName = "多服务联调：并发启动三个服务，独立运行；暂停/停止其一不影响其余")]
    public async Task MultipleServices_RunConcurrently_AndAreIsolated()
    {
        await using var fx = new FlowWorkspace();

        var flags = new[] { new ModuleFlag("hbm1"), new ModuleFlag("hbm2"), new ModuleFlag("hbm3") };
        var ports = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var flag in flags)
        {
            var port = FlowWorkspace.FreePort();
            ports[flag.Name] = port;
            fx.WriteProfile(flag, port);
        }
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(Version));
        foreach (var flag in flags)
        {
            fx.RegisterVersion(flag, Version, server.Url("/hb-1.0.0.zip"));
            (await fx.InstallAsync(flag, Version, null, CancellationToken.None))
                .Succeeded.Should().BeTrue($"安装 {flag.Name} 失败");
        }

        // ---- 并发启动：三个模块的 gate 互不相同，应当真并行 ----
        var starts = await Task.WhenAll(flags.Select(f => fx.StartAsync(f, Version, CancellationToken.None)));
        starts.Should().OnlyContain(r => r.Succeeded, "三个服务都应启动成功");

        fx.Lifecycle.RunningServices().Should().HaveCount(3);

        var pids = flags.Select(f => fx.Lifecycle.GetRuntimeState(f)!.Pid).ToArray();
        pids.Should().OnlyHaveUniqueItems("每个服务必须是独立进程，不能共用 PID");
        pids.Should().OnlyContain(p => FlowWorkspace.IsAlive(p));

        foreach (var flag in flags)
        {
            var port = ports[flag.Name];
            (await WaitPortAsync(port, answers: true))
                .Should().BeTrue($"{flag.Name} 的端口 {port} 必须应答");
        }

        // ---- 暂停中间那个：它的端口不再应答，其余两个照常 ----
        var paused = flags[1];
        (await fx.Lifecycle.PauseAsync(paused, OperationSource.User, CancellationToken.None))
            .Succeeded.Should().BeTrue();

        // SIGSTOP 的信号投递与内核 accept 队列都不是瞬时的：暂停返回后的一小段时间里，
        // 已在内核队列中的连接仍可能被代理/内核处理。这里等"确实不再应答"（有上限），
        // 而不是在暂停返回的同一毫秒断言——后者在 Linux 上偶发红，且与产品行为无关。
        (await WaitPortAsync(ports[paused.Name], answers: false))
            .Should().BeTrue("被暂停的服务不应答");
        FlowWorkspace.PortAnswers(ports[flags[0].Name]).Should().BeTrue("暂停一个服务不应影响另一个");
        FlowWorkspace.PortAnswers(ports[flags[2].Name]).Should().BeTrue("暂停一个服务不应影响另一个");

        // 被暂停的进程还在（不是被顺手停掉了）。
        FlowWorkspace.IsAlive(fx.Lifecycle.GetRuntimeState(paused)!.Pid).Should().BeTrue();

        // ---- 停掉第一个：只有它消失 ----
        (await fx.Lifecycle.StopAsync(flags[0], OperationSource.User, CancellationToken.None))
            .Succeeded.Should().BeTrue();

        (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.IsAlive(pids[0]))).Should().BeTrue();
        FlowWorkspace.PortAnswers(ports[flags[2].Name]).Should().BeTrue("停止一个服务不应影响另一个");
        FlowWorkspace.IsAlive(fx.Lifecycle.GetRuntimeState(paused)!.Pid).Should().BeTrue("停止别的服务不应连带暂停中的服务");

        // ---- 恢复中间那个：重新应答 ----
        (await fx.Lifecycle.ResumeAsync(paused, OperationSource.User, CancellationToken.None))
            .Succeeded.Should().BeTrue();
        (await WaitPortAsync(ports[paused.Name], answers: true))
            .Should().BeTrue("恢复后应重新应答");

        // ---- 全停：登记清空、进程全灭、端口全释放 ----
        foreach (var flag in flags)
        {
            if (fx.Lifecycle.GetRuntimeState(flag) is not null)
                (await fx.Lifecycle.StopAsync(flag, OperationSource.User, CancellationToken.None))
                    .Succeeded.Should().BeTrue();
        }

        fx.Lifecycle.RunningServices().Should().BeEmpty();
        foreach (var flag in flags)
        {
            var port = ports[flag.Name];
            (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.PortListening(port), TimeSpan.FromSeconds(30)))
                .Should().BeTrue($"{flag.Name} 停止后端口 {port} 必须释放");
        }
    }

    [Fact(DisplayName = "单飞仲裁：同一模块并发启动只成功一次（不重复拉起进程）")]
    public async Task SameModule_ConcurrentStart_OnlyOneSucceeds()
    {
        await using var fx = new FlowWorkspace();
        var flag = new ModuleFlag("hbm4");
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(flag, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(Version));
        fx.RegisterVersion(flag, Version, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(flag, Version, null, CancellationToken.None)).Succeeded.Should().BeTrue();

        // 同一 flag 并发两次：gate 按 service:{flag} 串行化，第二个进来时已登记 → 拒绝。
        var results = await Task.WhenAll(
            fx.Lifecycle.StartAsync(flag, Version, OperationSource.User, CancellationToken.None),
            fx.Lifecycle.StartAsync(flag, Version, OperationSource.User, CancellationToken.None));

        results.Count(r => r.Succeeded).Should().Be(1, "并发启动同一服务只能成功一次");
        results.Count(r => !r.Succeeded).Should().Be(1);
        results.Single(r => !r.Succeeded).Error!.Code.Code.Should().Be("app.service.alreadyRunning");

        fx.Lifecycle.RunningServices().Should().ContainSingle();
        (await WaitPortAsync(port, answers: true)).Should().BeTrue();
    }

    // 端口探活本身有 2s 的连接+读超时；三个 .NET 夹具在 2 核 runner 上冷启动也可能超过默认 10s。
    // 断言的是"最终应答/最终不应答"，给足上限；把它写成固定延时反而会把负载误判成缺陷。
    private static Task<bool> WaitPortAsync(int port, bool answers)
        => FlowWorkspace.WaitUntilAsync(
            () => FlowWorkspace.PortAnswers(port) == answers,
            TimeSpan.FromSeconds(30));
}
