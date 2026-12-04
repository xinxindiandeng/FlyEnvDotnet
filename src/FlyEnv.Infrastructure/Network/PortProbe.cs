using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using FlyEnv.Core.Monitoring;

namespace FlyEnv.Infrastructure.Network;

/// <summary>
/// TCP 端口占用探测（开发文档 I6 / A11 对账）。
/// 对账时检测「进程已死但声明端口仍被监听」→ 疑似被抢，广播告警（PortKill 处置见 A12）。
/// ponytail: 仅检测占用不识别占用者 PID（需平台 netstat/lsof 解析，A12 PortKill 时一并接入）。
/// </summary>
public static class PortProbe
{
    /// <summary>声明端口中任一被系统 TCP 监听即视为占用。</summary>
    public static bool AnyInUse(System.Collections.Generic.IEnumerable<int> ports)
    {
        var set = ports.ToHashSet();
        if (set.Count == 0)
            return false;

        // GetActiveTcpListeners 返回全部 LISTEN 端口（IPv4+IPv6），一次快照内存过滤。
        foreach (var listener in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
        {
            if (set.Contains(listener.Port))
                return true;
        }
        return false;
    }

    /// <summary>
    /// L2 端口探活（开发文档 I6 ProbePortAsync）：TCP 连 127.0.0.1:{port}。
    /// 连接成功=Healthy（测量建连延迟）；超时/拒绝=Unhealthy。
    /// </summary>
    public static async Task<ProbeResult> ProbePortAsync(int port, int timeoutMs, CancellationToken ct)
    {
        // Stopwatch 计时：环回建连亚毫秒，DateTimeOffset.UtcNow 分辨率不足。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            using (ct.Register(() => client.Dispose()))
            using (var timeout = new CancellationTokenSource(timeoutMs))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token))
            {
                await client.ConnectAsync(IPAddress.Loopback, port, linked.Token).ConfigureAwait(false);
            }

            sw.Stop();
            return new ProbeResult
            {
                ProbeName = "tcp",
                Status = HealthStatus.Healthy,
                Latency = sw.Elapsed,
                Detail = "127.0.0.1:" + port,
            };
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            sw.Stop();
            return new ProbeResult
            {
                ProbeName = "tcp",
                Status = HealthStatus.Unhealthy,
                Latency = sw.Elapsed,
                Detail = ex is OperationCanceledException ? "timeout" : ex.Message,
            };
        }
    }
}
