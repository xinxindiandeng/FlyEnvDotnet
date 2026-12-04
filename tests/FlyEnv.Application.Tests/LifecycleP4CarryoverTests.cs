using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 生命周期协调器 P4 结转用例（partial 分文件，夹具见 LifecycleCoordinatorTests.cs）。
/// 覆盖：端口登记（验收 11）/ shim 随版本切换（验收 12）/ 对账端口被抢告警（验收 11）。
/// </summary>
public partial class LifecycleCoordinatorTests
{
    /// <summary>启动后运行态含档案声明的监听端口（P4 验收 11 端口登记）。</summary>
    [Fact(DisplayName = "启动登记声明端口 → 运行态 Ports=[80,443]")]
    public async Task Start_RegistersDeclaredPorts()
    {
        var fx = await TestFixture.BuildAsync();
        try
        {
            await fx.RegisterInstalledAsync("nginx", "1.26.2");
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
            result.Succeeded.Should().BeTrue();

            var runtime = fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx"));
            runtime!.Ports.Should().BeEquivalentTo(new[] { 80, 443 });
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>启动写入 shim 指向当前版本 bin；版本切换后原子覆写指向新版本（P4 验收 12）。</summary>
    [Fact(DisplayName = "shim：启动写入 + 切换版本后覆写指向新 bin")]
    public async Task Shim_FollowsActiveVersion_OnStartAndSwitch()
    {
        var fx = await TestFixture.BuildAsync();
        try
        {
            await fx.RegisterInstalledAsync("nginx", "1.26.2");
            await fx.RegisterInstalledAsync("nginx", "1.27.0");
            var flag = new ModuleFlag("nginx");

            await fx.Coordinator.StartAsync(flag, "1.26.2", OperationSource.User, CancellationToken.None);
            var shimPath = ServiceShim.PathOf(fx.ShimsDir, "nginx");
            File.Exists(shimPath).Should().BeTrue();
            File.ReadAllText(shimPath).Should().Contain("1.26.2");

            // 切换 → shim 覆写为新版本路径（原子替换，无中间态残留）。
            var sw = await fx.Coordinator.SwitchVersionAsync(flag, "1.27.0", OperationSource.User, CancellationToken.None);
            sw.Succeeded.Should().BeTrue();
            var content = File.ReadAllText(shimPath);
            content.Should().Contain("1.27.0");
            content.Should().NotContain("1.26.2");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>对账：进程已死但声明端口仍被监听 → 清理孤儿 + 广播 portHeld 告警（P4 验收 11）。</summary>
    [Fact(DisplayName = "对账端口被抢 → 清孤儿 + ServiceAlerted(portHeld)")]
    public async Task Reconcile_DeadPidWithHeldPort_PublishesAlert()
    {
        // 占住一个随机空闲端口（模拟端口被其他进程持有）。
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var heldPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        var fx = await TestFixture.BuildAsync();
        try
        {
            // PID 999999 大概率不存在（对账按进程已死处理）。
            await fx.WriteRuntimeFileAsync("nginx", "1.26.2", 999999, new[] { heldPort });

            var result = await fx.Coordinator.ReconcileAsync(CancellationToken.None);

            result.Cleaned.Should().Be(1);
            await WaitForAnyEventAsync(fx,
                e => e is ServiceAlerted a && a.Flag.Name == "nginx" && a.AlertKey == "portHeld");
            fx.Events.OfType<ServiceAlerted>().Should()
                .Contain(a => a.Flag.Name == "nginx" && a.AlertKey == "portHeld");
        }
        finally
        {
            await fx.DisposeAsync();
            listener.Stop();
        }
    }

    /// <summary>对账：进程已死且端口未占用 → 仅清孤儿，不告警（防误报）。</summary>
    [Fact(DisplayName = "对账端口未占用 → 清孤儿且不告警")]
    public async Task Reconcile_DeadPidFreePort_NoAlert()
    {
        var fx = await TestFixture.BuildAsync();
        try
        {
            await fx.WriteRuntimeFileAsync("nginx", "1.26.2", 999999, new[] { 59999 });

            var result = await fx.Coordinator.ReconcileAsync(CancellationToken.None);

            result.Cleaned.Should().Be(1);
            fx.Events.OfType<ServiceAlerted>().Should().BeEmpty();
        }
        finally { await fx.DisposeAsync(); }
    }
}
