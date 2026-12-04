using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FlyEnv.Core.Monitoring;

namespace FlyEnv.Infrastructure.Network;

/// <summary>
/// L3 协议探活（开发文档 I6 / M1.3 探活列 / P4 步骤 4）。
/// 语义 = liveness（存活）：完成一次协议级往返即 Healthy，不校验业务就绪（readiness），
/// 因此 HTTP 探活接受任意状态行（404 也算服务在响应）、Redis 接受 +/- 应答（-NOAUTH 仍存活）。
/// 全部免凭据：MySQL 读握手包、PostgreSQL 发 SSLRequest、MongoDB 发 hello——不进认证流程。
/// 原生 TcpClient 逐协议手写帧（AOT 安全，无 HttpClient 生命周期管理；P12：BCL 即可覆盖）。
/// ponytail: 每次探活新建短连接（无连接池）；L3 周期 60s 量级可忽略，
/// 升级路径：探活专用连接池或 Unix domain socket 探活（MySQL/PG 本机回环免 TCP 栈）。
/// </summary>
public static class ProtocolProbes
{
    /// <summary>探活统一超时（连接+读写共享，与 L2 端口探活对齐）。</summary>
    private const int TimeoutMs = 1500;

    /// <summary>
    /// HTTP 探活（Nginx/Apache/Caddy/Tomcat/Elasticsearch 等）：GET 任意路径，
    /// 收到以 "HTTP/" 起始的状态行即存活（任意状态码）。
    /// </summary>
    /// <param name="port">HTTP 端口。</param>
    /// <param name="path">请求路径（如 "/"、"/ping"、"/_cluster/health"）。</param>
    /// <param name="ct">取消令牌。</param>
    public static Task<ProbeResult> HttpAsync(int port, string path, CancellationToken ct)
        => ProbeAsync("http", port, async (stream, token) =>
        {
            // HTTP/1.0 + Connection: close：响应完即断，无需解析 Content-Length/分块。
            var request = Encoding.ASCII.GetBytes("GET " + path + " HTTP/1.0\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(request, token).ConfigureAwait(false);
            var head = new byte[8]; // 仅取状态行前缀判协议（"HTTP/1."）。
            var read = await ReadAtLeastAsync(stream, head, head.Length, token).ConfigureAwait(false);
            var prefix = Encoding.ASCII.GetString(head, 0, read);
            return prefix.StartsWith("HTTP/", StringComparison.Ordinal)
                ? prefix[..Math.Min(prefix.Length, 12)].TrimEnd() // 截断换行与后续头字节
                : null;
        }, ct);

    /// <summary>
    /// Redis 探活（M1.3：PING）：inline 命令 PING，应答 +（成功）或 -（如 NOAUTH）均算存活。
    /// </summary>
    /// <param name="port">Redis 端口（默认 6379）。</param>
    /// <param name="ct">取消令牌。</param>
    public static Task<ProbeResult> RedisAsync(int port, CancellationToken ct)
        => ProbeAsync("redis", port, async (stream, token) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("PING\r\n"), token).ConfigureAwait(false);
            var line = await ReadLineAsync(stream, token).ConfigureAwait(false);
            // 严格校验 RESP 类型位：+/- 是 Redis 协议应答特征（防同端口其他服务误判）。
            return line is not null && (line.StartsWith('+') || line.StartsWith('-')) ? line : null;
        }, ct);

    /// <summary>
    /// MySQL/MariaDB 探活（M1.3：ping）：连接后服务端立即下发握手包，
    /// 校验包长度合法且协议版本为 9/10（无需登录即可确认「在监听且可服务」）。
    /// </summary>
    /// <param name="port">MySQL 端口（默认 3306）。</param>
    /// <param name="ct">取消令牌。</param>
    public static Task<ProbeResult> MySqlAsync(int port, CancellationToken ct)
        => ProbeAsync("mysql", port, async (stream, token) =>
        {
            // MySQL 包头：3 字节小端长度 + 1 字节序号；载荷首字节 = 协议版本（10 现行 / 9 老版）。
            var head = new byte[5];
            await stream.ReadExactlyAsync(head, token).ConfigureAwait(false);
            var len = head[0] | head[1] << 8 | head[2] << 16;
            var version = head[4];
            return len is > 0 and < 1_048_576 && version is 9 or 10
                ? "handshake v" + version.ToString(CultureInfo.InvariantCulture)
                : null;
        }, ct);

    /// <summary>
    /// PostgreSQL 探活（M1.3：pg_isready 等价）：发送 SSLRequest（8 字节），
    /// 收到任意应答字节（'S'/'N'/'E'）即存活——与 pg_isready 同样免凭据免启动开销。
    /// </summary>
    /// <param name="port">PostgreSQL 端口（默认 5432）。</param>
    /// <param name="ct">取消令牌。</param>
    public static Task<ProbeResult> PostgreSqlAsync(int port, CancellationToken ct)
        => ProbeAsync("postgres", port, async (stream, token) =>
        {
            // SSLRequest：长度 8 + 魔数 80877103（0x04D2162F，小端）。
            await stream.WriteAsync(new byte[] { 0x00, 0x00, 0x00, 0x08, 0x04, 0xD2, 0x16, 0x2F }, token).ConfigureAwait(false);
            var reply = new byte[1];
            var read = await stream.ReadAsync(reply, token).ConfigureAwait(false);
            // 任意单字节应答（S=支持 SSL / N=不支持 / E=协商错误）均证明服务端在响应。
            return read == 1 ? "ssl " + (char)reply[0] : null;
        }, ct);

    /// <summary>
    /// MongoDB 探活（M1.3：hello 命令）：发送 OP_MSG {hello:1}，校验应答操作码 2013。
    /// BSON 载荷手写（16 字节最小文档），不引驱动（P12：探活不值得拉 MongoDB.Driver）。
    /// </summary>
    /// <param name="port">MongoDB 端口（默认 27017）。</param>
    /// <param name="ct">取消令牌。</param>
    public static Task<ProbeResult> MongoDbAsync(int port, CancellationToken ct)
        => ProbeAsync("mongodb", port, async (stream, token) =>
        {
            await stream.WriteAsync(BuildMongoHello(), token).ConfigureAwait(false);
            var head = new byte[16]; // OP_MSG 应答头：长度/请求ID/响应ID/操作码。
            await stream.ReadExactlyAsync(head, token).ConfigureAwait(false);
            var opCode = BitConverter.ToInt32(head, 12);
            return opCode == 2013 ? "op_msg hello" : null;
        }, ct);

    /// <summary>
    /// Memcached 探活（M1.3：无协议外探活命令，用 version）：应答 "VERSION …" 即存活。
    /// </summary>
    /// <param name="port">Memcached 端口（默认 11211）。</param>
    /// <param name="ct">取消令牌。</param>
    public static Task<ProbeResult> MemcachedAsync(int port, CancellationToken ct)
        => ProbeAsync("memcached", port, async (stream, token) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("version\r\n"), token).ConfigureAwait(false);
            var line = await ReadLineAsync(stream, token).ConfigureAwait(false);
            return line is not null && line.StartsWith("VERSION", StringComparison.Ordinal) ? line : null;
        }, ct);

    /// <summary>
    /// RabbitMQ 探活（M1.3：AMQP 握手）：发送协议头 AMQP\0\0\9\1，
    /// 校验应答首字节为帧类型 1（METHOD 帧 = connection.start）。
    /// </summary>
    /// <param name="port">AMQP 端口（默认 5672）。</param>
    /// <param name="ct">取消令牌。</param>
    public static Task<ProbeResult> AmqpAsync(int port, CancellationToken ct)
        => ProbeAsync("amqp", port, async (stream, token) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("AMQP\x00\x00\x09\x01"), token).ConfigureAwait(false);
            var head = new byte[8]; // 帧类型(1)+通道(2)+长度(4)+载荷起始 1 字节。
            await stream.ReadExactlyAsync(head, token).ConfigureAwait(false);
            return head[0] == 0x01 ? "connection.start" : null;
        }, ct);

    /// <summary>
    /// 通用探活骨架：建连 → 协议校验器 → ProbeResult（校验器返回 null = Unhealthy）。
    /// IO 异常/超时统一降级 Unhealthy（探活失败路径，FLY901 显式失败）。
    /// </summary>
    /// <param name="name">协议名（ProbeResult.ProbeName 统一 "protocol"，明细含协议+端口）。</param>
    /// <param name="port">目标端口。</param>
    /// <param name="verify">协议校验器（返回明细或 null）。</param>
    /// <param name="ct">取消令牌。</param>
    private static async Task<ProbeResult> ProbeAsync(
        string name, int port, Func<NetworkStream, CancellationToken, Task<string?>> verify, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            using (ct.Register(() => client.Dispose()))
            using (var timeout = new CancellationTokenSource(TimeoutMs))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token))
            {
                await client.ConnectAsync(IPAddress.Loopback, port, linked.Token).ConfigureAwait(false);
                await using var stream = client.GetStream();
                var detail = await verify(stream, linked.Token).ConfigureAwait(false);
                sw.Stop();
                return detail is null
                    ? Unhealthy(name, port, sw.Elapsed, "unexpected reply")
                    : new ProbeResult
                    {
                        ProbeName = "protocol",
                        Status = HealthStatus.Healthy,
                        Latency = sw.Elapsed,
                        Detail = name + " 127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + " " + detail,
                    };
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
            sw.Stop();
            return Unhealthy(name, port, sw.Elapsed, ex is OperationCanceledException ? "timeout" : ex.Message);
        }
    }

    /// <summary>失败结果构造（ProbeName 统一 "protocol"：A7 聚合与测试按此识别 L3 明细）。</summary>
    private static ProbeResult Unhealthy(string name, int port, TimeSpan latency, string reason)
        => new()
        {
            ProbeName = "protocol",
            Status = HealthStatus.Unhealthy,
            Latency = latency,
            Detail = name + " 127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + " " + reason,
        };

    /// <summary>读一行（\r\n 或 \n 结尾，兼容裸 \n 的宽松服务端；最多 128 字节防恶意长行）。</summary>
    private static async Task<string?> ReadLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[128];
        var len = 0;
        while (len < buf.Length)
        {
            var b = new byte[1];
            var read = await stream.ReadAsync(b, ct).ConfigureAwait(false);
            if (read == 0)
                return null; // 连接被关：无应答行。
            if (b[0] == (byte)'\n')
                return Encoding.ASCII.GetString(buf, 0, len).TrimEnd('\r');
            buf[len++] = b[0];
        }
        return Encoding.ASCII.GetString(buf); // 超长截断（首行前缀足够判协议）。
    }

    /// <summary>读至少 min 字节（提前断开返回已读数；逐块填充避免依赖 Stream.ReadAtLeastAsync 重载差异）。</summary>
    private static async Task<int> ReadAtLeastAsync(NetworkStream stream, byte[] buffer, int min, CancellationToken ct)
    {
        var total = 0;
        while (total < min)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (read == 0)
                break; // 对端关闭：返回已读前缀（不足 min 由调用方按应答内容判定）。
            total += read;
        }
        return total;
    }

    /// <summary>构造 OP_MSG {hello:1} 请求（33 字节：16 头 + 1 节类型 + 16 BSON）。</summary>
    private static byte[] BuildMongoHello()
    {
        var msg = new byte[33];
        // 头：总长 33 / requestID 1 / responseTo 0 / opCode 2013（均小端）。
        WriteInt32LE(msg, 0, 33);
        WriteInt32LE(msg, 4, 1);
        WriteInt32LE(msg, 8, 0);
        WriteInt32LE(msg, 12, 2013);
        msg[16] = 0x00; // 节类型 0 = BODY。
        // BSON 文档：int32 总长(16) + int32 类型 0x10 + cstring "hello" + int32 值 1 + 结尾 0x00。
        WriteInt32LE(msg, 17, 16);
        msg[21] = 0x10;
        "hello"u8.CopyTo(msg.AsSpan(22));
        WriteInt32LE(msg, 28, 1);
        msg[32] = 0x00;
        return msg;
    }

    /// <summary>小端写 int32（BitConverter 需平台判断，手写确定序）。</summary>
    private static void WriteInt32LE(byte[] buf, int offset, int value)
    {
        buf[offset] = (byte)value;
        buf[offset + 1] = (byte)(value >> 8);
        buf[offset + 2] = (byte)(value >> 16);
        buf[offset + 3] = (byte)(value >> 24);
    }
}
