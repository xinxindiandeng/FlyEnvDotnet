using System.IO;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 生命周期协调器的**失败路径**（partial 分文件，夹具见 LifecycleCoordinatorTests.cs）。
///
/// 判据是「失败也要说清楚，而且不污染状态机」：每一种失败都必须有稳定错误码，
/// 且不能留下假运行态、假 PID 文件、或把后续启动卡死。这比「成功路径能跑通」更容易退化——
/// 一旦某条失败分支忘了清理登记，用户看到的就是「点启动没反应」「点停止卡十秒」，
/// 而成功路径的测试永远发现不了。
/// </summary>
public partial class LifecycleCoordinatorTests
{
    private static readonly ModuleFlag NginxFlag = new("nginx");
    private static readonly ModuleFlag PhpFlag = new("php");

    /// <summary>档案缺失（只装了包、档案没跟上）→ 启动前就失败，不去猜启动命令。</summary>
    [Fact(DisplayName = "启动：档案缺失 → Fail(profileMissing)，且不拉起进程")]
    public async Task Start_ProfileMissing_FailsBeforeSpawn()
    {
        var fx = await TestFixture.BuildAsync();
        try
        {
            // redis 没有 PlatformProfile.json：真实形态是扩展模块只下载了包、档案还没写。
            await fx.RegisterInstalledAsync("redis", "7.2.0");

            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("redis"), "7.2.0", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.profileMissing");
            fx.Executor.SpawnCount.Should().Be(0, "连档案都没有，不能凭 binLayout 猜一个命令去拉进程");
            fx.Coordinator.GetRuntimeState(new ModuleFlag("redis")).Should().BeNull();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>拉起进程抛异常（无权限/被拦）→ 如实报 startFailed，不登记、不写 PID 文件。</summary>
    [Fact(DisplayName = "启动：拉起进程抛异常 → Fail(startFailed)，不留运行态与 PID 文件")]
    public async Task Start_SpawnThrows_FailsWithStartFailed()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        fx.Executor.SpawnException = new InvalidOperationException("拒绝访问（0x5）");
        try
        {
            var result = await fx.Coordinator.StartAsync(
                NginxFlag, "1.26.2", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.startFailed");
            result.Error!.Message.Should().Contain("拒绝访问", "诊断正文必须带出真实原因，否则用户只能猜");
            fx.Coordinator.GetRuntimeState(NginxFlag).Should().BeNull();
            File.Exists(Path.Combine(fx.Root, "runtime", "nginx.json"))
                .Should().BeFalse("启动失败不能留下 PID 文件（下次对账会把它当成需要清理的孤儿）");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>树杀失败（进程拒绝终止）→ 报 stopFailed，但登记必须清掉。</summary>
    [Fact(DisplayName = "停止：树杀抛错 → Fail(stopFailed)，但登记必须清掉（不留假运行态）")]
    public async Task Stop_KillThrows_FailsButClearsRegistration()
    {
        // 用 php 档案：graceful 但没声明 StopCommand（PHP-FPM 形态）→ 停止直接走树杀。
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("php", "8.2.0");
        try
        {
            (await fx.Coordinator.StartAsync(PhpFlag, "8.2.0", OperationSource.User, CancellationToken.None))
                .Succeeded.Should().BeTrue();
            fx.Executor.KillException = new IOException("进程拒绝终止");

            var stop = await fx.Coordinator.StopAsync(PhpFlag, OperationSource.User, CancellationToken.None);

            stop.Succeeded.Should().BeFalse();
            stop.Error!.Code.Code.Should().Be("app.service.stopFailed");
            fx.Coordinator.GetRuntimeState(PhpFlag)
                .Should().BeNull("树杀失败也不能留着假运行态——否则 UI 永远显示运行中，用户再也点不动启动");

            // 真实状态是「进程可能还在、但已失去管理」→ 必须广播 Crashed 让上层处置（看门狗/对账）。
            await WaitForEventAsync(fx, s => s.Flag.Name == "php" && s.State == ServiceRunState.Crashed);
            fx.Events.OfType<ServiceStatusChanged>()
                .Should().Contain(s => s.Flag.Name == "php" && s.State == ServiceRunState.Crashed);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>版本切换：停旧失败 → switchFailed，且不能启动新版本（否则两个进程抢端口）。</summary>
    [Fact(DisplayName = "版本切换：停旧失败 → Fail(switchFailed)，且不去启动新版本")]
    public async Task SwitchVersion_StopFails_ReportsSwitchFailed()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("php", "8.2.0");
        try
        {
            (await fx.Coordinator.StartAsync(PhpFlag, "8.2.0", OperationSource.User, CancellationToken.None))
                .Succeeded.Should().BeTrue();
            var spawnsBefore = fx.Executor.SpawnCount;
            fx.Executor.KillException = new IOException("进程拒绝终止");

            var switched = await fx.Coordinator.SwitchVersionAsync(
                PhpFlag, "8.3.0", OperationSource.User, CancellationToken.None);

            switched.Succeeded.Should().BeFalse();
            switched.Error!.Code.Code.Should().Be("app.service.switchFailed");
            switched.Error!.Message.Should().Contain("停止旧版本失败", "失败原因必须指向真正失败的那一步");
            fx.Executor.SpawnCount.Should().Be(spawnsBefore,
                "旧版本没停掉就不能再起一个新版本——两个进程会抢同一个端口，症状是「切换后服务不可用」");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>重启一个没在跑的服务 = 启动（不是 notRunning）。</summary>
    [Fact(DisplayName = "重启：未运行时等同启动（不报 notRunning）")]
    public async Task Restart_WhenNotRunning_Starts()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            var result = await fx.Coordinator.RestartAsync(
                NginxFlag, "1.26.2", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            fx.Coordinator.GetRuntimeState(NginxFlag).Should().NotBeNull("重启没在跑的服务，语义就是启动它");
            fx.Executor.SpawnCount.Should().Be(1);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>启动失败不污染状态机：秒退后重试必须能成功，而不是卡在 alreadyRunning。</summary>
    [Fact(DisplayName = "启动失败不污染状态：秒退后重试能成功")]
    public async Task Start_AfterLivenessFailure_RetrySucceeds()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            fx.Executor.ProcessAlive = false;
            var first = await fx.Coordinator.StartAsync(
                NginxFlag, "1.26.2", OperationSource.User, CancellationToken.None);
            first.Error!.Code.Code.Should().Be("app.service.exitedAfterStart");

            // 修好环境（这里是让 Stub 报告进程存活）后重试。
            fx.Executor.ProcessAlive = true;
            var second = await fx.Coordinator.StartAsync(
                NginxFlag, "1.26.2", OperationSource.User, CancellationToken.None);

            second.Succeeded.Should().BeTrue(second.Error?.Message);
            fx.Coordinator.GetRuntimeState(NginxFlag)!.State.Should().Be(ServiceRunState.Running);
            fx.Executor.SpawnCount.Should().Be(2, "重试必须真的再拉一次进程");
        }
        finally { await fx.DisposeAsync(); }
    }
}
