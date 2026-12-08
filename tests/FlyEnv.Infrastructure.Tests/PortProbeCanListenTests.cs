using System.Net;
using System.Net.Sockets;
using FluentAssertions;
using FlyEnv.Infrastructure.Network;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// <see cref="PortProbe.CanListen"/> 契约：判据是「真去 bind 一次」，不是「端口有没有被监听」。
/// 这两者不等价——Windows 上 80/443 常被 http.sys 以保留方式占用：
/// 没有任何进程在 LISTEN，但 bind 会拿到 10013。nginx 就是死在那种情况下的。
/// </summary>
public class PortProbeCanListenTests
{
    [Fact(DisplayName = "端口被本进程占着 → CanListen=false")]
    public void CanListen_PortOccupied_ReturnsFalse()
    {
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        PortProbe.CanListen(port).Should().BeFalse();
    }

    [Fact(DisplayName = "端口刚释放 → CanListen=true（能绑就说明可用）")]
    public void CanListen_PortFree_ReturnsTrue()
    {
        int port;
        using (var listener = new TcpListener(IPAddress.Any, 0))
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        PortProbe.CanListen(port).Should().BeTrue();
    }

    [Theory(DisplayName = "非法端口 → false（不抛异常）")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(70000)]
    public void CanListen_InvalidPort_ReturnsFalse(int port)
        => PortProbe.CanListen(port).Should().BeFalse();
}
