using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.FlowTests;

/// <summary>
/// 全流程③：配置服务 → 启动 → 暂停 → 恢复 → 重启 → 停止，**每一步都用操作系统事实校验**。
///
/// 「进程监控防止操作未生效」在这里的落地方式：
/// 不看协调器自己的登记字段当证据（那等于让被测对象自证），而是看外部可观测事实——
/// 进程是否存在（PID）、端口是否应答、心跳文件是否还在增长、重启后 PID 是否真的变了。
/// 暂停/恢复尤其只能这样验：挂起和运行的进程"都存在"，只有"还会不会干活"能区分两者。
/// </summary>
public class ServiceFlowTests
{
    private static readonly ModuleFlag Svc = new("hbsvc");
    private const string Version = "1.0.0";

    [Fact(DisplayName = "生命周期全链路：启动/暂停/恢复/重启/停止，每步以进程事实校验")]
    public async Task Lifecycle_StartPauseResumeRestartStop_TracksRealProcessFacts()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(Version));
        fx.RegisterVersion(Svc, Version, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Svc, Version, null, CancellationToken.None)).Succeeded.Should().BeTrue();

        var extractDir = fx.ExtractDir(Svc, Version);
        var heartbeat = Path.Combine(extractDir, "heartbeat.txt");

        var states = new List<ServiceRunState>();
        using var sub = fx.Events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            if (e.Flag.Name == Svc.Name)
                lock (states) { states.Add(e.State); }
            return Task.CompletedTask;
        });

        // ---- 1. 启动：进程存在 + 端口真的会应答（不是"登记里写着 Running"）----
        var start = await fx.StartAsync(Svc, Version, CancellationToken.None);
        start.Succeeded.Should().BeTrue(start.Error?.Message);

        var runtime = fx.Lifecycle.GetRuntimeState(Svc);
        runtime.Should().NotBeNull();
        runtime!.State.Should().Be(ServiceRunState.Running);
        runtime.Ports.Should().Contain(port);
        FlowWorkspace.IsAlive(runtime.Pid).Should().BeTrue("启动后进程必须真实存在");

        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.PortAnswers(port)))
            .Should().BeTrue("启动后端口必须真的应答（连上且收到字节）");

        // 心跳在长：这是"进程在被调度"的正向证据。
        var hbRunning0 = FlowWorkspace.HeartbeatLines(heartbeat);
        await Task.Delay(400);
        var hbRunning1 = FlowWorkspace.HeartbeatLines(heartbeat);
        hbRunning1.Should().BeGreaterThan(hbRunning0, "运行中的进程应持续写心跳");

        // ---- 2. 暂停：进程还在，但不再被调度（心跳停止）；端口仍被占住 ----
        var pause = await fx.Lifecycle.PauseAsync(Svc, OperationSource.User, CancellationToken.None);
        pause.Succeeded.Should().BeTrue(pause.Error?.Message);

        fx.Lifecycle.GetRuntimeState(Svc)!.State.Should().Be(ServiceRunState.Paused);
        FlowWorkspace.IsAlive(runtime.Pid).Should().BeTrue("暂停不是停止：进程必须还在");

        var hbPaused = FlowWorkspace.HeartbeatLines(heartbeat);
        await Task.Delay(600);
        FlowWorkspace.HeartbeatLines(heartbeat)
            .Should().Be(hbPaused, "被挂起的进程不应再写心跳（这正是挂起生效的证据）");

        FlowWorkspace.PortListening(port).Should().BeTrue("挂起不释放端口：连接仍会被内核接受");
        FlowWorkspace.PortAnswers(port).Should().BeFalse("挂起后进程不再应答（连得上但没响应）");

        // ---- 3. 恢复：从原处继续，不重启（PID 不变、心跳恢复）----
        var resume = await fx.Lifecycle.ResumeAsync(Svc, OperationSource.User, CancellationToken.None);
        resume.Succeeded.Should().BeTrue(resume.Error?.Message);

        fx.Lifecycle.GetRuntimeState(Svc)!.State.Should().Be(ServiceRunState.Running);
        fx.Lifecycle.GetRuntimeState(Svc)!.Pid.Should().Be(runtime.Pid, "恢复不是重启：PID 必须保持不变");

        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.HeartbeatLines(heartbeat) > hbPaused))
            .Should().BeTrue("恢复后心跳必须继续增长");
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.PortAnswers(port)))
            .Should().BeTrue("恢复后端口必须重新应答");

        // ---- 4. 重启：换了一个进程（PID 变了、旧进程没了、端口仍可用）----
        var oldPid = runtime.Pid;
        var restart = await fx.Lifecycle.RestartAsync(Svc, Version, OperationSource.User, CancellationToken.None);
        restart.Succeeded.Should().BeTrue(restart.Error?.Message);

        var restarted = fx.Lifecycle.GetRuntimeState(Svc);
        restarted.Should().NotBeNull();
        restarted!.Pid.Should().NotBe(oldPid, "重启必须拉起新进程，而不是复用旧 PID");
        FlowWorkspace.IsAlive(oldPid).Should().BeFalse("重启后旧进程必须已经退出");
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.PortAnswers(port)))
            .Should().BeTrue("重启后端口必须由新进程接管");

        // ---- 5. 停止：登记清空 + 进程消失 + 端口释放 ----
        var stop = await fx.Lifecycle.StopAsync(Svc, OperationSource.User, CancellationToken.None);
        stop.Succeeded.Should().BeTrue(stop.Error?.Message);

        fx.Lifecycle.GetRuntimeState(Svc).Should().BeNull("停止后运行态登记必须清空");
        (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.IsAlive(restarted.Pid)))
            .Should().BeTrue("停止后进程必须真的消失");
        (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.PortListening(port)))
            .Should().BeTrue("停止后端口必须释放");

        // 状态轨迹：只允许 Running/Paused/Stopped 三类，绝不出现 Crashed
        //（主动暂停/停止被误报成崩溃，是上一批修掉的缺陷，这里把它钉成端到端门禁）。
        await FlowWorkspace.WaitUntilAsync(() =>
        {
            lock (states) { return states.Count >= 5; }
        });
        lock (states)
        {
            states.Should().NotContain(ServiceRunState.Crashed, "主动操作不应产生崩溃态");
            states.Should().Contain(ServiceRunState.Paused);
            states.Should().Contain(ServiceRunState.Stopped);
        }
    }

    [Fact(DisplayName = "幂等边界：未运行时暂停报 notRunning；运行中恢复报 notPaused")]
    public async Task PauseResume_RejectsWrongState()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(Version));
        fx.RegisterVersion(Svc, Version, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Svc, Version, null, CancellationToken.None)).Succeeded.Should().BeTrue();

        // 未运行 → 暂停：必须明确失败，不能"成功"（否则 UI 会显示一个不存在的暂停态）。
        var pauseIdle = await fx.Lifecycle.PauseAsync(Svc, OperationSource.User, CancellationToken.None);
        pauseIdle.Succeeded.Should().BeFalse();
        pauseIdle.Error!.Code.Code.Should().Be("app.service.notRunning");

        (await fx.StartAsync(Svc, Version, CancellationToken.None)).Succeeded.Should().BeTrue();

        // 运行中（未暂停）→ 恢复：必须拒绝。对正常运行的服务发 SIGCONT 是无意义信号，
        // 更重要的是它会把状态错标成"刚从暂停恢复"，掩盖真实的暂停入口是否可用。
        var resumeRunning = await fx.Lifecycle.ResumeAsync(Svc, OperationSource.User, CancellationToken.None);
        resumeRunning.Succeeded.Should().BeFalse();
        resumeRunning.Error!.Code.Code.Should().Be("app.service.notPaused");

        // 已暂停 → 再暂停：拒绝（Windows 挂起计数会让"点一次恢复没反应"）。
        (await fx.Lifecycle.PauseAsync(Svc, OperationSource.User, CancellationToken.None)).Succeeded.Should().BeTrue();
        var pauseAgain = await fx.Lifecycle.PauseAsync(Svc, OperationSource.User, CancellationToken.None);
        pauseAgain.Succeeded.Should().BeFalse();
        pauseAgain.Error!.Code.Code.Should().Be("app.service.alreadyPaused");
    }

    [Fact(DisplayName = "挂起状态下停止：仍能干净停止（先恢复再停，不靠超时兜底）")]
    public async Task Stop_WhilePaused_StopsCleanly()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(Version));
        fx.RegisterVersion(Svc, Version, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Svc, Version, null, CancellationToken.None)).Succeeded.Should().BeTrue();
        (await fx.StartAsync(Svc, Version, CancellationToken.None)).Succeeded.Should().BeTrue();

        var pid = fx.Lifecycle.GetRuntimeState(Svc)!.Pid;
        (await fx.Lifecycle.PauseAsync(Svc, OperationSource.User, CancellationToken.None)).Succeeded.Should().BeTrue();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var stop = await fx.Lifecycle.StopAsync(Svc, OperationSource.User, CancellationToken.None);
        sw.Stop();

        stop.Succeeded.Should().BeTrue(stop.Error?.Message);
        fx.Lifecycle.GetRuntimeState(Svc).Should().BeNull();
        (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.IsAlive(pid))).Should().BeTrue();

        // 关键：不能靠 10s graceful 超时兜底。挂起中的进程收不到信号，
        // 若停止路径不先恢复，这里必然要等满超时（那种"点了停止卡十秒"的体验）。
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5),
            "挂起进程应先恢复再停，不应等 graceful 超时");
    }

    [Fact(DisplayName = "进程监控：外部杀掉进程 → 协调器收尸并广播 Crashed（不是一直显示运行中）")]
    public async Task ExternalKill_PublishesCrashed()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(Version));
        fx.RegisterVersion(Svc, Version, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Svc, Version, null, CancellationToken.None)).Succeeded.Should().BeTrue();
        (await fx.StartAsync(Svc, Version, CancellationToken.None)).Succeeded.Should().BeTrue();

        var pid = fx.Lifecycle.GetRuntimeState(Svc)!.Pid;

        var crashed = false;
        using var sub = fx.Events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            if (e.Flag.Name == Svc.Name && e.State == ServiceRunState.Crashed)
                crashed = true;
            return Task.CompletedTask;
        });

        // 绕过协调器直接杀进程：模拟崩溃/被任务管理器结束。
        using (var p = System.Diagnostics.Process.GetProcessById(pid))
            p.Kill(entireProcessTree: true);

        (await FlowWorkspace.WaitUntilAsync(() => crashed, TimeSpan.FromSeconds(10)))
            .Should().BeTrue("进程被外部杀掉后必须广播 Crashed");
        (await FlowWorkspace.WaitUntilAsync(() => fx.Lifecycle.GetRuntimeState(Svc) is null))
            .Should().BeTrue("崩溃后必须清掉运行态登记，避免 UI 一直显示运行中");
    }
}
