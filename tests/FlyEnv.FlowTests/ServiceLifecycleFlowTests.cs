using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.FlowTests;

/// <summary>
/// 服务全流程闭环：安装 → 启动 → 切换 / 停止 → 卸载，每一步都用**外部可观测事实**校验
/// （进程是否存活、端口是否应答、磁盘目录是否还在、索引是否还有条目、事件是否送达）。
///
/// 与 <see cref="ServiceFlowTests"/> 的分工：那边测「一个服务运行期的状态机」
/// （暂停/恢复/重启/收尸）；这里测「一个服务从装到卸的完整旅程」，
/// 以及**失败之后还能不能恢复**（产物不全 → 报错；端口被占 → 失败；修好后必须能起来）。
/// 只断言「成功/失败」是不够的：一条链路里每一步的副作用都要能独立观测，
/// 否则「安装成功」可能只是写了一条索引，「卸载成功」可能只是删了一条索引。
/// </summary>
public class ServiceLifecycleFlowTests
{
    private static readonly ModuleFlag Svc = new("hbflow");
    private const string V1 = "1.0.0";
    private const string V2 = "2.0.0";

    [Fact(DisplayName = "闭环：安装 → 启动 → 停止 → 卸载 → 再启动报未安装（磁盘/索引/事件逐项校验）")]
    public async Task Install_Start_Stop_Uninstall_ClosesTheLoop()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(V1));
        fx.RegisterVersion(Svc, V1, server.Url("/hb-1.0.0.zip"));

        // ---- 1. 安装：解压目录必须真的落盘（只写索引 = 假安装）----
        var install = await fx.InstallAsync(Svc, V1, null, CancellationToken.None);
        install.Succeeded.Should().BeTrue($"安装必须成功：{install.Error}");

        var extractDir = fx.ExtractDir(Svc, V1);
        Directory.Exists(extractDir).Should().BeTrue("安装完成后解压目录必须真的存在");
        var binName = Path.GetFileName(FlowWorkspace.FixtureBinaryPath);
        File.Exists(Path.Combine(extractDir, binName))
            .Should().BeTrue("解压目录里必须有可执行文件，否则启动必然报 binMissing");

        // ---- 2. 启动：进程事实 + 端口事实 + 心跳事实 ----
        (await fx.StartAsync(Svc, V1, CancellationToken.None)).Succeeded.Should().BeTrue();

        var runtime = fx.Lifecycle.GetRuntimeState(Svc);
        runtime.Should().NotBeNull();
        runtime!.Version.Should().Be(V1);
        runtime.InstallPath.Should().Be(extractDir, "运行态必须指向这个版本自己的解压目录");
        FlowWorkspace.IsAlive(runtime.Pid).Should().BeTrue("启动后进程必须真实存在");
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.PortAnswers(port)))
            .Should().BeTrue("启动后端口必须真的应答");
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.HeartbeatLines(Path.Combine(extractDir, "heartbeat.txt")) > 0))
            .Should().BeTrue("服务必须真的在被调度（心跳在长）");

        // ---- 3. 停止：登记清空 + 进程消失 + 端口释放 ----
        (await fx.Lifecycle.StopAsync(Svc, OperationSource.User, CancellationToken.None)).Succeeded.Should().BeTrue();
        fx.Lifecycle.GetRuntimeState(Svc).Should().BeNull("停止后运行态登记必须清空");
        (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.IsAlive(runtime.Pid)))
            .Should().BeTrue("停止后进程必须真的消失");
        (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.PortListening(port)))
            .Should().BeTrue("停止后端口必须释放");

        // ---- 4. 卸载：目录删除 + 索引移除 + 事件送达 ----
        var kinds = new List<string>();
        using var sub = fx.Events.Subscribe<PackageEvent>((e, _) =>
        {
            lock (kinds) { kinds.Add(e.Kind); }
            return Task.CompletedTask;
        });

        var identity = PackageManager.BuildIdentity(Svc, V1, fx.Packages.Platform);
        var uninstall = await fx.Packages.Manager.UninstallAsync(identity, CancellationToken.None);
        uninstall.Succeeded.Should().BeTrue($"卸载必须成功：{uninstall.Error?.Message}");

        Directory.Exists(extractDir).Should().BeFalse("卸载必须删磁盘目录——只删索引就是上一版的假卸载");
        (await fx.Packages.Manager.ListAsync(Svc, CancellationToken.None))
            .Should().BeEmpty("索引里不能留下已卸版本的条目");
        (await FlowWorkspace.WaitUntilAsync(
                () => { lock (kinds) { return kinds.Contains(PackageEventKinds.Uninstalled); } },
                TimeSpan.FromSeconds(5)))
            .Should().BeTrue("卸载必须广播 uninstalled（界面靠它收起配置/日志页签）");

        // ---- 5. 卸载后再启动：必须如实报未安装，而不是「启动了但马上没了」----
        var again = await fx.StartAsync(Svc, V1, CancellationToken.None);
        again.Succeeded.Should().BeFalse("包都卸了，不能再启动");
        again.Error!.Code.Code.Should().Be("app.service.notInstalled");
        fx.Lifecycle.GetRuntimeState(Svc).Should().BeNull();
    }

    [Fact(DisplayName = "版本切换：停旧启新（新 PID / 新目录 / 新心跳）；卸载旧版不影响运行中的新版")]
    public async Task SwitchVersion_RestartsOnNewVersion_AndUninstallingOldKeepsNewRunning()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server1 = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(V1));
        await using var server2 = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(V2));
        fx.RegisterVersion(Svc, V1, server1.Url("/hb-1.0.0.zip"));
        fx.RegisterVersion(Svc, V2, server2.Url("/hb-2.0.0.zip"));

        (await fx.InstallAsync(Svc, V1, null, CancellationToken.None)).Succeeded.Should().BeTrue("前置：装 1.0.0");
        (await fx.InstallAsync(Svc, V2, null, CancellationToken.None)).Succeeded.Should().BeTrue("前置：装 2.0.0");

        var dir1 = fx.ExtractDir(Svc, V1);
        var dir2 = fx.ExtractDir(Svc, V2);
        var hb1 = Path.Combine(dir1, "heartbeat.txt");
        var hb2 = Path.Combine(dir2, "heartbeat.txt");

        (await fx.StartAsync(Svc, V1, CancellationToken.None)).Succeeded.Should().BeTrue();
        var oldPid = fx.Lifecycle.GetRuntimeState(Svc)!.Pid;
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.HeartbeatLines(hb1) > 0))
            .Should().BeTrue("前置：旧版本必须在写心跳");

        // ---- 切换：旧进程必须退场，新版本接管同一端口 ----
        var switched = await fx.Lifecycle.SwitchVersionAsync(Svc, V2, OperationSource.User, CancellationToken.None);
        switched.Succeeded.Should().BeTrue($"切换必须成功：{switched.Error?.Message}");

        var runtime = fx.Lifecycle.GetRuntimeState(Svc);
        runtime.Should().NotBeNull();
        runtime!.Version.Should().Be(V2);
        runtime.InstallPath.Should().Be(dir2, "切换后运行态必须指向新版本的解压目录");
        runtime.Pid.Should().NotBe(oldPid, "切换必须拉起新进程，而不是复用旧 PID");
        (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.IsAlive(oldPid)))
            .Should().BeTrue("旧版本进程必须已经退出");
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.PortAnswers(port)))
            .Should().BeTrue("新版本必须接管同一端口");
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.HeartbeatLines(hb2) > 0))
            .Should().BeTrue("新版本必须在自己目录里写心跳");

        var hb1Frozen = FlowWorkspace.HeartbeatLines(hb1);
        await Task.Delay(400);
        FlowWorkspace.HeartbeatLines(hb1)
            .Should().Be(hb1Frozen, "旧版本已退出，不能再往旧目录写心跳");

        // ---- 卸载旧版本：目录删掉，但正在跑的新版本一点不能动 ----
        var identity1 = PackageManager.BuildIdentity(Svc, V1, fx.Packages.Platform);
        var uninstall = await fx.Packages.Manager.UninstallAsync(identity1, CancellationToken.None);
        uninstall.Succeeded.Should().BeTrue($"卸载旧版本必须成功：{uninstall.Error?.Message}");

        Directory.Exists(dir1).Should().BeFalse("旧版本目录必须被删掉");
        Directory.Exists(dir2).Should().BeTrue("正在运行的版本目录不能被碰");
        fx.Lifecycle.GetRuntimeState(Svc)!.Pid.Should().Be(runtime.Pid, "卸载旧版本不能重启或停掉新版本");
        FlowWorkspace.PortAnswers(port).Should().BeTrue("卸载旧版本后服务必须仍在应答");
    }

    [Fact(DisplayName = "产物不全：删掉可执行文件后启动 → 报 binMissing（点名缺的文件 + 期望路径），不留运行态")]
    public async Task Start_WithIncompleteProduct_ReportsBinMissing()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(V1));
        fx.RegisterVersion(Svc, V1, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Svc, V1, null, CancellationToken.None)).Succeeded.Should().BeTrue();

        var extractDir = fx.ExtractDir(Svc, V1);
        var binName = Path.GetFileName(FlowWorkspace.FixtureBinaryPath);
        var bin = Path.Combine(extractDir, binName);
        File.Exists(bin).Should().BeTrue("前置：安装产物里应当有可执行文件");
        File.Delete(bin);

        var start = await fx.StartAsync(Svc, V1, CancellationToken.None);

        start.Succeeded.Should().BeFalse("可执行文件都没了，不能报启动成功");
        start.Error!.Code.Code.Should().Be("app.service.binMissing");
        start.Error!.Message.Should().Contain(binName, "错误必须点名缺的是哪个可执行文件");
        start.Error!.Message.Should().Contain(extractDir, "错误必须给出期望路径（含安装目录），否则用户无从修");
        fx.Lifecycle.GetRuntimeState(Svc).Should().BeNull("启动失败不能留下运行态登记");
        FlowWorkspace.PortListening(port).Should().BeFalse("启动失败不能有进程占着端口");
    }

    [Fact(DisplayName = "崩溃恢复：外部杀掉进程 → 收尸 Crashed → 重启回到 Running（新 PID 接管端口）")]
    public async Task CrashThenRestart_RecoversToRunning()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(V1));
        fx.RegisterVersion(Svc, V1, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Svc, V1, null, CancellationToken.None)).Succeeded.Should().BeTrue();
        (await fx.StartAsync(Svc, V1, CancellationToken.None)).Succeeded.Should().BeTrue();

        var pid = fx.Lifecycle.GetRuntimeState(Svc)!.Pid;
        var crashed = false;
        using var sub = fx.Events.Subscribe<ServiceStatusChanged>((e, _) =>
        {
            if (e.Flag.Name == Svc.Name && e.State == ServiceRunState.Crashed)
                crashed = true;
            return Task.CompletedTask;
        });

        // 绕过协调器直接杀进程：模拟崩溃 / 被任务管理器结束。
        using (var p = Process.GetProcessById(pid))
            p.Kill(entireProcessTree: true);

        (await FlowWorkspace.WaitUntilAsync(() => crashed, TimeSpan.FromSeconds(10)))
            .Should().BeTrue("进程被外部杀掉后必须广播 Crashed");
        (await FlowWorkspace.WaitUntilAsync(() => fx.Lifecycle.GetRuntimeState(Svc) is null))
            .Should().BeTrue("崩溃后必须清掉运行态登记，避免 UI 一直显示运行中");

        // 崩溃不是终态：用户点重启必须能真的把服务拉回来。
        var restart = await fx.Lifecycle.RestartAsync(Svc, V1, OperationSource.User, CancellationToken.None);
        restart.Succeeded.Should().BeTrue($"崩溃后重启必须成功：{restart.Error?.Message}");

        var runtime = fx.Lifecycle.GetRuntimeState(Svc);
        runtime.Should().NotBeNull();
        runtime!.State.Should().Be(ServiceRunState.Running);
        runtime.Pid.Should().NotBe(pid, "重启必须拉起新进程");
        FlowWorkspace.IsAlive(runtime.Pid).Should().BeTrue();
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.PortAnswers(port)))
            .Should().BeTrue("重启后端口必须重新应答");
    }

    [Fact(DisplayName = "端口被占：启动如实失败（不留运行中登记），端口释放后重试能成功")]
    public async Task PortTaken_StartFails_ThenRetrySucceeds()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Svc, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(V1));
        fx.RegisterVersion(Svc, V1, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Svc, V1, null, CancellationToken.None)).Succeeded.Should().BeTrue();

        using (var blocker = new TcpListener(IPAddress.Loopback, port))
        {
            blocker.Start();
            try
            {
                var blocked = await fx.StartAsync(Svc, V1, CancellationToken.None);
                if (blocked.Succeeded)
                {
                    // 存活窗口内进程还没死透（runner 负载高时会这样）：不能就此算通过——
                    // 它最终会退出，运行态必须被收尸，否则界面会一直显示一个不存在的服务。
                    (await FlowWorkspace.WaitUntilAsync(
                            () => fx.Lifecycle.GetRuntimeState(Svc) is null, TimeSpan.FromSeconds(15)))
                        .Should().BeTrue("端口被占的进程会退出，运行态必须被收尸");
                }
                else
                {
                    blocked.Error!.Code.Code.Should().BeOneOf(
                        "app.service.exitedAfterStart", "app.service.startFailed");
                    fx.Lifecycle.GetRuntimeState(Svc).Should().BeNull("启动失败不能留下运行态登记");
                }
            }
            finally
            {
                blocker.Stop();
            }
        }

        // 端口释放后重试：一次失败不能把状态机卡死（"已在运行"是最典型的污染形态）。
        (await FlowWorkspace.WaitUntilAsync(() => !FlowWorkspace.PortListening(port)))
            .Should().BeTrue("前置：占位监听必须已经释放");
        var retry = await fx.StartAsync(Svc, V1, CancellationToken.None);
        retry.Succeeded.Should().BeTrue($"端口释放后必须能起来：{retry.Error?.Message}");
        (await FlowWorkspace.WaitUntilAsync(() => FlowWorkspace.PortAnswers(port)))
            .Should().BeTrue("重试成功后端口必须真的应答");
    }
}
