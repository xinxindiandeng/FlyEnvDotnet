using System.Net;
using System.Net.Sockets;
using System.Text;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Network;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// L3 协议探活测试（M1.3 / P4 步骤 4）。
/// 脚本化本地 TCP 服务模拟各协议应答（真实 socket 往返，无 mock 框架）；
/// 覆盖：各协议存活/异常应答/端口不通三类路径 + 目录端口选取约定。
/// </summary>
public class ProtocolProbesTests
{
    /// <summary>
    /// 起一个一次性脚本 TCP 服务：接受单连接 → 执行脚本（读写流）→ 关闭。
    /// 返回实际监听端口（端口 0 自动分配，测试互不冲突）。
    /// </summary>
    /// <param name="script">连接脚本（收发字节）。</param>
    private static async Task<int> ServeAsync(Func<NetworkStream, Task> script)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // 后台接受单连接并跑脚本；探活完成后由调用方 Stop 兜底回收。
        _ = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                await script(stream);
            }
            catch (Exception)
            {
                // 探活方提前断开（如校验失败即返回）：服务端静默退出。
            }
            finally
            {
                listener.Stop();
            }
        });
        await Task.Yield(); // 让监听就绪（Start 后 Accept 挂起即可建连）。
        return port;
    }

    /// <summary>读满 n 字节（脚本侧辅助）。</summary>
    private static async Task<byte[]> ReadAsync(NetworkStream stream, int count)
    {
        var buf = new byte[count];
        await stream.ReadExactlyAsync(buf);
        return buf;
    }

    /// <summary>写字节（脚本侧辅助：统一 byte[] 重载，避免 span/memory 转换噪音）。</summary>
    private static async Task WriteAsync(NetworkStream stream, string text)
        => await stream.WriteAsync(Encoding.ASCII.GetBytes(text));

    /// <summary>
    /// 读走完整 HTTP 请求头（读到空行为止）。若服务端留未读入站数据就关闭，Windows 发 RST
    /// 会丢弃已写出的应答，客户端读到「远程主机强迫关闭」而非应答（偶发失败根因）。
    /// </summary>
    private static async Task DrainRequestAsync(NetworkStream stream)
    {
        var buffer = new byte[512];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total));
            if (read == 0)
                return;
            total += read;
            if (buffer.AsSpan(0, total).IndexOf("\r\n\r\n"u8) >= 0)
                return;
        }
    }

    [Fact(DisplayName = "HTTP：状态行 HTTP/ 起始 → Healthy（任意状态码，liveness 语义）")]
    public async Task Http_StatusLine_IsHealthy()
    {
        var port = await ServeAsync(async s =>
        {
            await DrainRequestAsync(s); // 读走请求头，确保服务端关闭时无未读入站数据（避免 RST 丢应答）
            await WriteAsync(s, "HTTP/1.0 404 Not Found\r\nConnection: close\r\n\r\n");
        });
        var r = await ProtocolProbes.HttpAsync(port, "/", CancellationToken.None);
        r.Status.Should().Be(HealthStatus.Healthy);
        r.ProbeName.Should().Be("protocol");
        // Detail 截取状态行前缀（首读可能只有 8 字节分片）：只需确认协议前缀进入明细。
        r.Detail.Should().StartWith("http 127.0.0.1:").And.Contain("HTTP/");
    }

    [Fact(DisplayName = "HTTP：非 HTTP 应答 → Unhealthy（unexpected reply）")]
    public async Task Http_GarbageReply_IsUnhealthy()
    {
        var port = await ServeAsync(async s =>
        {
            await DrainRequestAsync(s);
            // 带换行 + 先读走请求：客户端能在正常 FIN 前拿到完整行，走 "unexpected reply" 分支。
            await WriteAsync(s, "GARBAGE!!!\r\n");
        });
        var r = await ProtocolProbes.HttpAsync(port, "/", CancellationToken.None);
        r.Status.Should().Be(HealthStatus.Unhealthy);
        r.Detail.Should().Contain("unexpected reply");
    }

    [Fact(DisplayName = "Redis：+PONG → Healthy；端口不通 → Unhealthy")]
    public async Task Redis_PongHealthy_AndDeadPortUnhealthy()
    {
        var port = await ServeAsync(async s =>
        {
            var req = Encoding.ASCII.GetString(await ReadAsync(s, 6));
            req.Should().Be("PING\r\n");
            await WriteAsync(s, "+PONG\r\n");
        });
        var ok = await ProtocolProbes.RedisAsync(port, CancellationToken.None);
        ok.Status.Should().Be(HealthStatus.Healthy);
        ok.Detail.Should().Contain("+PONG");

        // 端口不通（脚本服务已退出）：建连失败 → Unhealthy，不抛异常。
        var dead = await ProtocolProbes.RedisAsync(port, CancellationToken.None);
        dead.Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact(DisplayName = "MySQL：握手包协议版本 10 → Healthy；版本异常 → Unhealthy")]
    public async Task MySql_HandshakeV10()
    {
        var port = await ServeAsync(async s =>
        {
            // 服务端连上即推握手包（客户端不发数据）：len=5, seq=0, 版本 10。
            await s.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x00 });
        });
        (await ProtocolProbes.MySqlAsync(port, CancellationToken.None))
            .Status.Should().Be(HealthStatus.Healthy);

        // 协议版本字节非 9/10 → 判非 MySQL。
        var bad = await ServeAsync(async s =>
            await s.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x00, 0x07, 0x00, 0x00, 0x00, 0x00 }));
        (await ProtocolProbes.MySqlAsync(bad, CancellationToken.None))
            .Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact(DisplayName = "PostgreSQL：SSLRequest 8 字节 → 收 'N' 应答 Healthy")]
    public async Task PostgreSql_SslRequestReplyN()
    {
        var port = await ServeAsync(async s =>
        {
            var req = await ReadAsync(s, 8);
            req.Should().Equal(new byte[] { 0x00, 0x00, 0x00, 0x08, 0x04, 0xD2, 0x16, 0x2F });
            await s.WriteAsync(new byte[] { (byte)'N' });
        });
        var r = await ProtocolProbes.PostgreSqlAsync(port, CancellationToken.None);
        r.Status.Should().Be(HealthStatus.Healthy);
        r.Detail.Should().Contain("ssl N");
    }

    [Fact(DisplayName = "MongoDB：OP_MSG hello 请求 → opCode 2013 应答 Healthy")]
    public async Task Mongo_HelloOpMsg()
    {
        var port = await ServeAsync(async s =>
        {
            // 校验请求帧：33 字节，opCode=2013，BSON 含 "hello"。
            var req = await ReadAsync(s, 33);
            BitConverter.ToInt32(req, 12).Should().Be(2013);
            Encoding.ASCII.GetString(req, 22, 5).Should().Be("hello");
            var resp = new byte[16];
            BitConverter.GetBytes(2013).CopyTo(resp, 12); // opCode=2013（长度/ID 域探活不校验）。
            await s.WriteAsync(resp);
        });
        (await ProtocolProbes.MongoDbAsync(port, CancellationToken.None))
            .Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact(DisplayName = "Memcached：version → VERSION 应答 Healthy")]
    public async Task Memcached_VersionReply()
    {
        var port = await ServeAsync(async s =>
        {
            (Encoding.ASCII.GetString(await ReadAsync(s, 9))).Should().Be("version\r\n");
            await WriteAsync(s, "VERSION 1.6.0\r\n");
        });
        var r = await ProtocolProbes.MemcachedAsync(port, CancellationToken.None);
        r.Status.Should().Be(HealthStatus.Healthy);
        r.Detail.Should().Contain("VERSION 1.6.0");
    }

    [Fact(DisplayName = "AMQP：协议头 → 帧类型 1（connection.start）应答 Healthy")]
    public async Task Amqp_ConnectionStart()
    {
        var port = await ServeAsync(async s =>
        {
            (Encoding.ASCII.GetString(await ReadAsync(s, 8))).Should().Be("AMQP\x00\x00\x09\x01");
            // 帧类型 1（METHOD）+ 通道 0 + 长度 + class-id 0x000A（connection）。
            await s.WriteAsync(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x0A, 0x00, 0x0A });
        });
        var r = await ProtocolProbes.AmqpAsync(port, CancellationToken.None);
        r.Status.Should().Be(HealthStatus.Healthy);
        r.Detail.Should().Contain("connection.start");
    }

    [Fact(DisplayName = "目录：flag 唯一 + 端口选取约定（默认口→首口→默认口回退）")]
    public void Catalog_FlagsUniqueAndPortSelection()
    {
        ModuleL3Probes.All.Select(p => p.Flag.Name).Should().OnlyHaveUniqueItems();
        ModuleL3Probes.All.Should().OnlyContain(p => p.DefaultPort > 0);

        // 含默认口 → 默认口；不含 → 首口；空 → 默认口。
        ModuleL3Probes.SelectPort([1025, 8025], 8025).Should().Be(8025);
        ModuleL3Probes.SelectPort([3307, 3308], 3306).Should().Be(3307);
        ModuleL3Probes.SelectPort([], 6379).Should().Be(6379);
    }

    [Fact(DisplayName = "目录：条目委托真实往返（自定义端口场景 → 选声明首口）")]
    public async Task Catalog_EntryProbesDeclaredPort()
    {
        // Mailpit 条目默认口 8025；声明端口不含 8025 时回退首口（自定义端口场景）。
        var port = await ServeAsync(async s =>
        {
            await DrainRequestAsync(s);
            await WriteAsync(s, "HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n");
        });
        var mailpit = ModuleL3Probes.All.Single(p => p.Flag.Name == "mailpit");
        var r = await mailpit.Probe([port], CancellationToken.None);
        r.Status.Should().Be(HealthStatus.Healthy);
        r.Detail.Should().StartWith("http 127.0.0.1:");
    }
}
