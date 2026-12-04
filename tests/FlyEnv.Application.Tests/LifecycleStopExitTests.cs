using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FluentAssertions;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 停止收尾语义的回归用例（2026-12-04 UI 全链路实测暴露的缺陷）。
/// <para>
/// 现场日志（停 nginx）：
/// <code>
/// [22:09:19 WRN] graceful 停止返回 1，回退树杀 nginx
/// [22:09:19 WRN] 服务进程退出（崩溃/自然终止）nginx v1.28.3 pid=10600，已收尸并广播 Crashed
/// [22:09:19 INF] 服务已停止 nginx pid=10600
/// </code>
/// 两条独立缺陷：
/// ① <b>不等真退出</b>：admin 命令返回 0 只代表信号送达，进程还在退。紧接着的 Start 让新进程写好
///    <c>logs/nginx.pid</c>，老 master 退出时无条件 unlink 该文件 → 下次 <c>nginx -s quit</c> 找不到
///    pid 文件、退出码 1（就是日志里那行 WRN 的来源）。顺带还埋着「老进程仍占监听端口」的隐患。
/// ② <b>错序广播</b>：退出监视在停止流程收尾期间醒来，抢先广播 Crashed，随后停止路径又广播 Stopped。
///    UI 会闪一下崩溃态，任何「按 Crashed 触发处置」的消费方（看门狗/对账）也会把主动停止误判成异常退出。
/// </para>
/// </summary>
public partial class LifecycleCoordinatorTests
{
    /// <summary>graceful 停止成功但进程仍在退出中 → StopAsync 不得先返回（缺陷①）。</summary>
    [Fact(DisplayName = "停止 → 等进程真退出才返回（graceful 是异步退出）")]
    public async Task Stop_GracefulSuccess_WaitsForRealExit()
    {
        // Given：注入 5s 等退出窗口（Stub 的进程退出由 SignalExit 控制）
        var fx = await TestFixture.BuildAsync(stopExitWindow: TimeSpan.FromSeconds(5));
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        try
        {
            // When：graceful 停止（RunExitCode 默认 0 = 信号送达成功），进程尚未退出
            var stop = fx.Coordinator.StopAsync(new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);
            await Task.Delay(200);

            // Then：StopAsync 仍在等真退出，不能已经返回
            stop.IsCompleted.Should().BeFalse(
                "graceful 命令返回 0 只说明信号送达；进程没退就返回会让紧随的 Start 与老进程抢 pid 文件/端口");

            // 放行退出 → 正常收尾
            fx.Executor.SignalExit();
            var result = await stop.WaitAsync(TimeSpan.FromSeconds(5));
            result.Succeeded.Should().BeTrue();
            fx.Executor.KillCount.Should().Be(0, "进程是自己退的，不该再补一刀树杀");
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();
            await WaitForEventAsync(fx, s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Stopped);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>树杀回退期间进程退出 → 只广播 Stopped，绝不广播 Crashed（缺陷②）。</summary>
    [Fact(DisplayName = "树杀回退期间进程退出 → 只广播 Stopped，不广播 Crashed")]
    public async Task Stop_KillFallback_DoesNotPublishCrashed()
    {
        // Given：nginx 在跑，graceful 失败（退出码 1）→ 必走树杀；树杀触发退出并卡住，
        //        把「停止收尾中」这个窗口拉长到足以让退出监视必然跑完（否则竞态偶发）。
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        fx.Executor.RunExitCode = 1;
        fx.Executor.SignalExitOnKill = true;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Executor.KillGate = gate;
        try
        {
            // When：停止（卡在树杀内部，退出监视此刻醒来）
            var stop = fx.Coordinator.StopAsync(new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);
            await Task.Delay(300);

            // Then：此刻不得出现 Crashed —— 这是用户主动停止，不是崩溃
            fx.Events.OfType<ServiceStatusChanged>()
                .Should().NotContain(s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Crashed,
                    "主动停止期间进程退出属预期，广播 Crashed 会让 UI 闪崩溃态、看门狗误判异常退出");

            // 放行 → 收尾只留一个终态 Stopped
            gate.SetResult();
            var result = await stop.WaitAsync(TimeSpan.FromSeconds(5));
            result.Succeeded.Should().BeTrue();
            await WaitForEventAsync(fx, s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Stopped);
            fx.Events.OfType<ServiceStatusChanged>()
                .Where(s => s.Flag.Name == "nginx").Select(s => s.State)
                .Should().BeEquivalentTo(new[] { ServiceRunState.Running, ServiceRunState.Stopped },
                    "状态轨迹应为 Running → Stopped，中间不夹 Crashed");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>graceful 失败但进程其实已不在 → 视为已停止，不做无对象的树杀（缺陷①的表象分支）。</summary>
    [Fact(DisplayName = "graceful 失败但进程已不在 → 视为已停止，不树杀")]
    public async Task Stop_GracefulFailsButProcessGone_TreatsAsStopped()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        // 模拟：进程在 graceful 期间已经没了（pid 文件被删/进程先一步退出），admin 命令因此返回 1。
        fx.Executor.RunExitCode = 1;
        fx.Executor.ProcessAlive = false;
        try
        {
            var result = await fx.Coordinator.StopAsync(
                new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            fx.Executor.KillCount.Should().Be(0, "进程已经不在，树杀没有对象");
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();
            await WaitForEventAsync(fx, s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Stopped);
        }
        finally { await fx.DisposeAsync(); }
    }
}
