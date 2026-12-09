using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// 极简 Redis 客户端（RESP2）：只够发一条命令、读一条回复。
/// </summary>
/// <remarks>
/// 为什么不引 StackExchange.Redis：这里要验的是"产品装出来的那个 redis-server
/// 真的在按协议应答"。用第三方库去连，等于连"库能不能连上"，而不是"这个包能不能用"；
/// 而且引一个库会给 e2e 项目加一份与产品无关的依赖。
/// 协议只有五种前缀（+ - : $ *），解析 40 行就够，且失败时能原样打印服务端返回的字节。
/// </remarks>
internal static class RedisLite
{
    /// <summary>发一条命令并返回回复的原始文本（已去掉协议前缀）。</summary>
    /// <param name="port">端口。</param>
    /// <param name="parts">命令与参数（如 <c>SET k v</c>）。</param>
    /// <returns>回复内容；错误回复以 <c>ERR:</c> 开头返回，由调用方断言。</returns>
    public static async Task<string> CommandAsync(int port, params string[] parts)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
        await using var stream = client.GetStream();

        // RESP2 数组：*<n>\r\n 之后每项 $<len>\r\n<bytes>\r\n
        var builder = new StringBuilder();
        builder.Append('*').Append(parts.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        foreach (var part in parts)
        {
            var bytes = Encoding.UTF8.GetBytes(part);
            builder.Append('$').Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            builder.Append(part).Append("\r\n");
        }
        await stream.WriteAsync(Encoding.UTF8.GetBytes(builder.ToString())).ConfigureAwait(false);

        return await ReadReplyAsync(stream).ConfigureAwait(false);
    }

    // 读一条回复。只实现本文件用到的四种：简单串、错误、整数、批量串。
    private static async Task<string> ReadReplyAsync(NetworkStream stream)
    {
        var prefix = await ReadLineAsync(stream).ConfigureAwait(false);
        if (prefix.Length == 0)
            return string.Empty;

        var kind = prefix[0];
        var rest = prefix[1..];
        switch (kind)
        {
            case '+':
            case ':':
                return rest;
            case '-':
                // 错误也原样返回：调用方断言"必须成功"时能看到服务端到底说了什么。
                return "ERR:" + rest;
            case '$':
                if (!int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var len) || len < 0)
                    return string.Empty;
                var buffer = new byte[len + 2]; // 带尾部 CRLF
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(read)).ConfigureAwait(false);
                    if (n == 0)
                        break;
                    read += n;
                }
                return Encoding.UTF8.GetString(buffer, 0, Math.Min(len, read));
            default:
                return prefix;
        }
    }

    // 逐字节读到 CRLF：不能按"读一行文本"处理，二进制安全的批量串里可能有 \r。
    private static async Task<string> ReadLineAsync(NetworkStream stream)
    {
        var bytes = new List<byte>(32);
        var one = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(one.AsMemory(0, 1)).ConfigureAwait(false);
            if (n == 0)
                break;
            if (one[0] == (byte)'\r')
            {
                var next = await stream.ReadAsync(one.AsMemory(0, 1)).ConfigureAwait(false);
                if (next == 0 || one[0] == (byte)'\n')
                    break;
                bytes.Add(one[0]);
                continue;
            }
            bytes.Add(one[0]);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}

/// <summary>
/// 极简 SMTP 客户端：投递一封信，用于证明邮件服务器真的收下了它。
/// </summary>
/// <remarks>
/// 判据刻意分成两段：SMTP 返回 250（服务端收下）+ 管理 API 能查到这封信
/// （信真的进了存储）。只看 250 是不够的——有些实现在 DATA 阶段直接吞掉正文再回 250。
/// </remarks>
internal static class SmtpLite
{
    /// <summary>投递一封纯文本邮件。</summary>
    /// <param name="port">SMTP 端口。</param>
    /// <param name="from">发件人。</param>
    /// <param name="to">收件人。</param>
    /// <param name="subject">主题（用随机串，便于在 API 里定位）。</param>
    /// <param name="body">正文。</param>
    /// <returns>异步任务。</returns>
    public static async Task SendAsync(int port, string from, string to, string subject, string body)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };

        await ExpectAsync(reader, 220, "服务端问候").ConfigureAwait(false);
        await SendAsync(reader, writer, "EHLO e2e.local", 250, "EHLO").ConfigureAwait(false);
        await SendAsync(reader, writer, $"MAIL FROM:<{from}>", 250, "MAIL FROM").ConfigureAwait(false);
        await SendAsync(reader, writer, $"RCPT TO:<{to}>", 250, "RCPT TO").ConfigureAwait(false);
        await SendAsync(reader, writer, "DATA", 354, "DATA").ConfigureAwait(false);

        // 头部与正文之间必须空行；正文以单独一行的 "." 结束。
        writer.Write($"Subject: {subject}\r\nFrom: {from}\r\nTo: {to}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{body}\r\n.\r\n");
        await ExpectAsync(reader, 250, "正文提交").ConfigureAwait(false);

        await SendAsync(reader, writer, "QUIT", 221, "QUIT").ConfigureAwait(false);
    }

    private static async Task SendAsync(StreamReader reader, StreamWriter writer, string line, int expected, string what)
    {
        writer.Write(line + "\r\n");
        await ExpectAsync(reader, expected, what + "（" + line + "）").ConfigureAwait(false);
    }

    // 读多行响应：以 "250-" 续行、以 "250 " 结束。只认最终行，避免把续行当结论。
    private static async Task ExpectAsync(StreamReader reader, int expected, string what)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line is null)
                throw new InvalidOperationException($"SMTP {what}：连接在读到响应前被关闭");

            if (line.Length < 3
                || !int.TryParse(line.AsSpan(0, 3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                throw new InvalidOperationException($"SMTP {what}：无法解析响应「{line}」");

            if (code == expected && (line.Length == 3 || line[3] == ' '))
                return;

            // 续行（"250-"）继续读；其他代码直接失败，并把服务端原话带出去。
            if (code == expected && line[3] == '-')
                continue;

            throw new InvalidOperationException($"SMTP {what}：期望 {expected}，实际「{line}」");
        }
    }
}
