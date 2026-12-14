using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FlyEnv.FlowTests;

/// <summary>
/// 极简 HTTP/1.1 文件服务（只服务一段内存字节），用于把「下载」这一环变成**可控的本地链路**。
///
/// 为什么不用 HttpListener：Windows 上非管理员需要预先 URL ACL 才能监听非 localhost 前缀，
/// CI 与本地表现不一致；裸 TcpListener 没有这个约束，Linux 上也一样。
/// 为什么要「分块慢写」：DownloadService 按 80KB 读一次、读一次报一次进度。
/// 若服务端一口气把 1MB 全塞进内核缓冲，客户端可能一次读满，进度就只跳一次——
/// 那样「下载进度」这条断言等于没测（它证明不了进度是**逐步**上报的）。
/// 这里每块之间 sleep 10ms，保证至少产生多个中间进度点。
/// </summary>
public sealed class MiniHttpServer : IAsyncDisposable
{
    private const int ChunkSize = 64 * 1024;
    private static readonly TimeSpan ChunkDelay = TimeSpan.FromMilliseconds(10);

    private readonly TcpListener _listener;
    private readonly byte[] _body;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _requestLog = new();
    private readonly Task _acceptLoop;

    /// <summary>构造并立即开始监听 127.0.0.1 的随机端口。</summary>
    /// <param name="body">要提供的文件内容。</param>
    public MiniHttpServer(byte[] body)
    {
        _body = body;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>实际监听端口（0 传入时由系统分配）。</summary>
    public int Port { get; }

    /// <summary>收到的请求行快照（诊断/断点续传断言用）。</summary>
    public IReadOnlyList<string> Requests => _requestLog.ToArray();

    /// <summary>构造某个路径的完整下载地址。</summary>
    /// <param name="path">URL 路径（如 "/hb-1.0.0.zip"）。</param>
    public string Url(string path) => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{Port}{path}");

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (SocketException) { return; }
            catch (ObjectDisposedException) { return; }

            // 每连接独立处理：一个客户端出错不能拖垮服务（否则后续用例莫名超时）。
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var head = await ReadHeadAsync(stream).ConfigureAwait(false);
                if (head is null)
                    return;

                var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                _requestLog.Enqueue(lines.Length > 0 ? lines[0] : "(empty)");

                var rangeHeader = lines
                    .Skip(1)
                    .FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
                var offset = ParseRangeStart(rangeHeader);

                var status = offset > 0 ? "206 Partial Content" : "200 OK";
                var builder = new StringBuilder();
                builder.Append("HTTP/1.1 ").Append(status).Append("\r\n");
                builder.Append("Content-Length: ")
                    .Append((_body.Length - offset).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                builder.Append("Content-Type: application/octet-stream\r\n");
                builder.Append("Accept-Ranges: bytes\r\n");
                if (offset > 0)
                {
                    builder.Append("Content-Range: bytes ")
                        .Append(offset.ToString(CultureInfo.InvariantCulture)).Append('-')
                        .Append((_body.Length - 1).ToString(CultureInfo.InvariantCulture)).Append('/')
                        .Append(_body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                }
                builder.Append("Connection: close\r\n\r\n");

                var header = Encoding.ASCII.GetBytes(builder.ToString());
                await stream.WriteAsync(header).ConfigureAwait(false);

                for (var pos = offset; pos < _body.Length; pos += ChunkSize)
                {
                    var len = Math.Min(ChunkSize, _body.Length - pos);
                    await stream.WriteAsync(_body.AsMemory(pos, len)).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    await Task.Delay(ChunkDelay).ConfigureAwait(false);
                }
            }
            catch (IOException) { /* 客户端提前断开（取消/超时）：忽略 */ }
            catch (ObjectDisposedException) { /* 服务关闭竞态：忽略 */ }
        }
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream stream)
    {
        var buffer = new byte[4096];
        var sb = new StringBuilder();
        while (sb.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) < 0)
        {
            var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0)
                return sb.Length > 0 ? sb.ToString() : null;
            sb.Append(Encoding.ASCII.GetString(buffer, 0, read));
            if (sb.Length > 64 * 1024)
                return null; // 防御：异常请求头不无限吃内存
        }
        return sb.ToString();
    }

    private static int ParseRangeStart(string? rangeHeader)
    {
        if (rangeHeader is null)
            return 0;
        // 形如 "Range: bytes=1234-"
        var idx = rangeHeader.IndexOf('=');
        if (idx < 0)
            return 0;
        var spec = rangeHeader[(idx + 1)..].Trim();
        var dash = spec.IndexOf('-');
        if (dash <= 0)
            return 0;
        return int.TryParse(spec[..dash], NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) ? start : 0;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        try { await _acceptLoop.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
