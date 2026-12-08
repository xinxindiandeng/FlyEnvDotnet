using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// FUNC-01 真实启停完善：启动存活自检 + 运行中退出收尸。
/// 覆盖三条状态真实性路径：
/// 1) 秒退进程 → 启动失败（exitedAfterStart），不登记虚假 Running；
/// 2) 运行中进程自然退出 → 自动收尸广播 Crashed，状态与真实进程一致；
/// 3) 手动停止后旧进程退出晚到 → 不误删/不重复广播（按 pid 精确移除）。
/// </summary>
public partial class LifecycleCoordinatorTests
{
    /// <summary>启动后进程秒退（存活自检失败）→ Fail(exitedAfterStart) + 不登记 + 无 Running 广播。</summary>
    [Fact(DisplayName = "启动后秒退 → Fail(exitedAfterStart) + 不登记虚假 Running")]
    public async Task Start_ProcessExitsImmediately_ReturnsFail()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            // Given:Stub 判定进程已死（模拟 bin 秒退）
            fx.Executor.ProcessAlive = false;

            // When:启动
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            // Then:明确失败 + 无运行态登记 + 无 Running 事件
            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.exitedAfterStart");
            fx.Executor.SpawnCount.Should().Be(1);
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();
            fx.Events.OfType<ServiceStatusChanged>()
                .Should().NotContain(s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Running);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 启动秒退时，错误消息必须带上子进程自己打的 stderr。
    /// </summary>
    /// <remarks>
    /// 判据是「原因」而不是「失败」：CI 上 nginx 的一句
    /// <c>[emerg] bind() to [::]:50359 failed</c> 就因为没人保留 stderr 而消失了，
    /// 只剩「启动后立即退出」，排查只能从头再来一遍。
    /// </remarks>
    [Fact(DisplayName = "启动秒退 → 错误消息带上子进程 stderr，且压成单行")]
    public async Task Start_ProcessExitsImmediately_MessageCarriesChildStderr()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            fx.Executor.ProcessAlive = false;
            fx.Executor.SpawnStderr = "nginx: [emerg] bind() to [::]:50359 failed\r\nnginx: [emerg] still alive\r\n";

            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.exitedAfterStart");
            result.Error.Message.Should().Contain("[emerg] bind() to [::]:50359 failed");
            result.Error.Message.Should().NotContain("\n").And.NotContain("\r",
                "消息会经 CLI/UI 单行展示，换行会把它截断在半句话上");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>秒退但子进程一句话都没说 → 如实写「没有输出」，不编造原因。</summary>
    [Fact(DisplayName = "启动秒退且无输出 → 消息如实标注「子进程没有输出」")]
    public async Task Start_ProcessExitsSilently_SaysSo()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            fx.Executor.ProcessAlive = false;

            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Message.Should().Contain("没有输出");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>运行中进程自然退出 → 收尸：移除登记 + 广播 Crashed（状态真实化）。</summary>
    [Fact(DisplayName = "运行中进程退出 → 自动收尸广播 Crashed")]
    public async Task Start_ProcessExitsLater_CleansUpAndBroadcastsCrashed()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            // Given:启动成功（进程存活）
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
            result.Succeeded.Should().BeTrue();
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().NotBeNull();

            // When:进程自然退出（外部杀死，监视感知）
            fx.Executor.SignalExit();

            // Then:自动收尸 → 登记移除 + 广播 Crashed
            await WaitForEventAsync(fx, s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Crashed);
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();
            fx.Events.OfType<ServiceStatusChanged>().Should().Contain(s =>
                s.Flag.Name == "nginx" && s.State == ServiceRunState.Crashed);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>手动停止后旧进程退出信号晚到 → 不再收尸（登记已移除，不产生 Crashed 误报）。</summary>
    [Fact(DisplayName = "手动停止后旧进程退出晚到 → 不重复收尸/不误报 Crashed")]
    public async Task StopThenExitSignal_DoesNotBroadcastCrashed()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            // Given:启动 → 手动停止（graceful 停止路径已移除登记）
            await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
            await WaitForEventAsync(fx, s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Running);
            var stop = await fx.Coordinator.StopAsync(new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);
            stop.Succeeded.Should().BeTrue();

            // When:旧进程的退出信号此时才到（KillTree 晚于登记移除）
            fx.Executor.SignalExit();
            await Task.Delay(120); // 给监视任务醒来的窗口

            // Then:无 Crashed 广播（登记已移除，TryRemove 竞态落空）
            fx.Events.OfType<ServiceStatusChanged>()
                .Should().NotContain(s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Crashed);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>旧进程退出信号在新进程登记后才到 → 按 pid 精确移除，不误删新登记、不误报 Crashed。</summary>
    [Fact(DisplayName = "旧 pid 退出信号晚到 → 不误删新登记（pid 精确移除守卫）")]
    public async Task OldPidExitSignal_DoesNotRemoveNewRuntime()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            // Given:递增 pid；启动服务 #1（pid1）后手动停止（移除登记，但旧监视仍挂起等待 pid1 退出）
            fx.Executor.UseIncrementingPids = true;
            await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
            var pid1 = fx.Executor.LastSpawnedPid;
            var stop = await fx.Coordinator.StopAsync(new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);
            stop.Succeeded.Should().BeTrue();

            // When:重启服务 #2（pid2 登记为新条目）；随后 pid1 的退出信号才到（旧监视醒来）
            var second = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
            second.Succeeded.Should().BeTrue();
            var pid2 = fx.Executor.LastSpawnedPid;
            pid2.Should().NotBe(pid1);

            fx.Executor.SignalExit(pid1); // 旧进程退出晚到
            await Task.Delay(150);        // 给旧监视任务醒来窗口

            // Then:新登记仍在（pid 不匹配未误删）+ 无 Crashed 误报
            var runtime = fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx"));
            runtime.Should().NotBeNull();
            runtime!.Pid.Should().Be(pid2);
            fx.Events.OfType<ServiceStatusChanged>()
                .Should().NotContain(s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Crashed);
        }
        finally { await fx.DisposeAsync(); }
    }
}
