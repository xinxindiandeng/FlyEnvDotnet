using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Monitoring;
using FlyEnv.Infrastructure.Network;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// I6 采集器测试（P4 步骤 1）。
/// ProcTreeMetricsCollector：真实进程记账（RSS/句柄>0、CPU 差分、退出后 null）；
/// PortProbe.ProbePortAsync：监听端口 Healthy / 未监听 Unhealthy（L2 探活传输）。
/// </summary>
public class ProcTreeMetricsCollectorTests
{
    [Fact(DisplayName = "采集：真实进程 → RSS/句柄 >0；退出后 → null")]
    public async Task CollectTree_LiveProcess_ReturnsMetrics()
    {
        var collector = new ProcTreeMetricsCollector();
        // 长驻真实进程（ping 30s / sleep 30s，跨平台）。
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 30 127.0.0.1") { UseShellExecute = false }
            : new ProcessStartInfo("sleep", "30") { UseShellExecute = false };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("测试进程启动失败");

        try
        {
            var first = await collector.CollectTreeAsync(proc.Id, CancellationToken.None);
            first.Should().NotBeNull();
            first!.RssBytes.Should().BeGreaterThan(0);
            first.Handles.Should().BeGreaterThan(0);
            first.CpuPercent.Should().BeGreaterThanOrEqualTo(0); // 首采无基线=0。

            // 二采：差分 CPU% 有基线（仍应 ≥0 且不越界）。
            await Task.Delay(200);
            var second = await collector.CollectTreeAsync(proc.Id, CancellationToken.None);
            second.Should().NotBeNull();
            second!.CpuPercent.Should().BeInRange(0, 100.0 * Environment.ProcessorCount);
        }
        finally
        {
            proc.Kill(entireProcessTree: true);
        }

        // 进程退出 → null（调用方视服务已停）。
        await Task.Delay(300);
        var gone = await collector.CollectTreeAsync(proc.Id, CancellationToken.None);
        gone.Should().BeNull();
    }

    [Fact(DisplayName = "端口探活：监听中 → Healthy；未监听 → Unhealthy")]
    public async Task ProbePort_ReflectsListenerState()
    {
        // 起 TCP 监听。
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var ok = await PortProbe.ProbePortAsync(port, 500, CancellationToken.None);
            ok.ProbeName.Should().Be("tcp");
            ok.Status.Should().Be(HealthStatus.Healthy);
            ok.Latency.Should().BeGreaterThanOrEqualTo(TimeSpan.Zero);
        }
        finally { listener.Stop(); }

        // 停止监听后 → Unhealthy。
        // ponytail: 不断言「快速失败」——Windows 对已停监听端口丢 SYN 等满超时，Linux 立即 RST，平台行为差异。
        var fail = await PortProbe.ProbePortAsync(port, 500, CancellationToken.None);
        fail.Status.Should().Be(HealthStatus.Unhealthy);
    }
}
