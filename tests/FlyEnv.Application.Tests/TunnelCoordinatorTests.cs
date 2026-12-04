using System.Globalization;
using System.IO;
using System.Threading;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Sites;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Sites;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 隧道协调器测试（A15 / P4 结转验收 10）。
/// 覆盖：未启用拒绝 / 正常拉起（cloudflared 参数）/ 单飞拒绝 / 停止树杀 / 状态查询。
/// </summary>
public sealed class TunnelCoordinatorTests
{
    /// <summary>装配夹具：临时 SiteStore（写入一个站点）+ Stub 执行器。</summary>
    private static (TunnelCoordinator Coordinator, StubCommandExecutor Executor, string Root) Build(bool tunnelEnabled)
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-tunnel-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new SiteStore(Path.Combine(root, "sites.json"));
        store.SaveAsync(new SiteSpec
        {
            Name = "demo.test",
            Root = root,
            Tunnel = new SiteTunnel { Enabled = tunnelEnabled, LocalUrl = "http://127.0.0.1:9000" },
        }, CancellationToken.None).GetAwaiter().GetResult();

        var executor = new StubCommandExecutor();
        var coordinator = new TunnelCoordinator(new KeyedLock(), executor, store, LoggingBootstrapper.Configure());
        return (coordinator, executor, root);
    }

    [Fact(DisplayName = "隧道：站点未启用 → Fail(disabled) 不拉起")]
    public async Task Start_Disabled_Fails()
    {
        var (coordinator, executor, root) = Build(tunnelEnabled: false);
        try
        {
            var result = await coordinator.StartAsync("demo.test", CancellationToken.None);
            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.tunnel.disabled");
            executor.SpawnCount.Should().Be(0);
        }
        finally { TryCleanup(root); }
    }

    [Fact(DisplayName = "隧道：已启用 → 拉起 cloudflared（--url/--hostname）+ 登记 PID")]
    public async Task Start_Enabled_SpawnsCloudflared()
    {
        var (coordinator, executor, root) = Build(tunnelEnabled: true);
        try
        {
            var result = await coordinator.StartAsync("demo.test", CancellationToken.None);
            result.Succeeded.Should().BeTrue();
            executor.SpawnCount.Should().Be(1);
            executor.LastSpawnRequest!.FileName.Should().Be("cloudflared");
            executor.LastSpawnRequest.Arguments.Should().Contain("tunnel")
                .And.Contain("http://127.0.0.1:9000")
                .And.Contain("demo.test");
            coordinator.Status("demo.test").Should().NotBeNull();
            coordinator.Status("demo.test")!.Pid.Should().Be(StubCommandExecutor.StubPid);
        }
        finally { TryCleanup(root); }
    }

    [Fact(DisplayName = "隧道：单飞 → 重复启动 Fail(alreadyRunning)")]
    public async Task Start_Twice_RejectedBySingleFlight()
    {
        var (coordinator, executor, root) = Build(tunnelEnabled: true);
        try
        {
            await coordinator.StartAsync("demo.test", CancellationToken.None);
            var second = await coordinator.StartAsync("demo.test", CancellationToken.None);
            second.Succeeded.Should().BeFalse();
            second.Error!.Code.Code.Should().Be("app.tunnel.alreadyRunning");
            executor.SpawnCount.Should().Be(1);
        }
        finally { TryCleanup(root); }
    }

    [Fact(DisplayName = "隧道：停止 → 树杀登记 PID + 状态清空；再停 → Fail(notRunning)")]
    public async Task Stop_KillsTreeAndClearsStatus()
    {
        var (coordinator, executor, root) = Build(tunnelEnabled: true);
        try
        {
            await coordinator.StartAsync("demo.test", CancellationToken.None);

            var stop = await coordinator.StopAsync("demo.test", CancellationToken.None);
            stop.Succeeded.Should().BeTrue();
            executor.KillCount.Should().Be(1);
            coordinator.Status("demo.test").Should().BeNull();

            var again = await coordinator.StopAsync("demo.test", CancellationToken.None);
            again.Succeeded.Should().BeFalse();
            again.Error!.Code.Code.Should().Be("app.tunnel.notRunning");
        }
        finally { TryCleanup(root); }
    }

    // 清理临时目录（失败不阻断测试结果）。
    private static void TryCleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
