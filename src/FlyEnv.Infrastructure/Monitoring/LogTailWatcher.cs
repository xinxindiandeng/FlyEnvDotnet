using System.Text;
using System.Threading.Channels;

namespace FlyEnv.Infrastructure.Monitoring;

/// <summary>
/// 日志 tail 观察器（开发文档 I6）：轮询文件增量 + 错误模式匹配 + 背压 DropOldest。
/// 决策：轮询（默认 1s）而非 FSWatch —— 跨平台事件语义差异大、轮询对 log 足够。
/// 生产用 RunAsync 常驻；测试/单次拉取用 PumpOnceAsync + DrainMatched（确定性）。
/// ponytail: 不追踪轮转文件（rotate 后同名重建 → offset 重置从头 tail 一次，可接受）。
/// </summary>
public sealed class LogTailWatcher
{
    /// <summary>默认错误模式（大小写不敏感包含匹配）。</summary>
    public static readonly IReadOnlyList<string> DefaultPatterns = new[] { "error", "fatal", "panic", "critical", "exception" };

    private readonly string _logFile;
    private readonly IReadOnlyList<string> _patterns;
    private readonly Channel<string> _matched;
    private readonly TimeSpan _pollInterval;
    // 单次增量读缓冲（日志轮询间隔内的增量；1s×热日志足够，避免逐字节分配）。
    private readonly byte[] Buffer = new byte[64 * 1024];
    private long _offset;
    private bool _sawFile;

    /// <summary>构造观察器。</summary>
    /// <param name="logFile">日志文件路径（可暂不存在）。</param>
    /// <param name="patterns">错误模式（null=默认五类）。</param>
    /// <param name="capacity">匹配缓冲容量（满时 DropOldest）。</param>
    /// <param name="pollInterval">轮询间隔（生产默认 1s）。</param>
    public LogTailWatcher(string logFile, IReadOnlyList<string>? patterns = null,
        int capacity = 256, TimeSpan? pollInterval = null)
    {
        _logFile = logFile;
        _patterns = patterns ?? DefaultPatterns;
        _matched = Channel.CreateBounded<string>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1);
    }

    /// <summary>单次拉取增量：从上次 offset 读新字节，按字节扫描行（\n 分隔，兼容 \r\n）。</summary>
    public async Task PumpOnceAsync(CancellationToken ct)
    {
        if (!File.Exists(_logFile))
            return;

        await using var stream = new FileStream(_logFile, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete); // 日志写入方并发持有，必须共享读。

        // 首见文件：跳过既有内容（只看新增）；后续见文件变短：按轮转重置。
        if (!_sawFile)
        {
            _offset = stream.Length;
            _sawFile = true;
            return;
        }

        if (stream.Length <= _offset)
            return;
        if (stream.Length < _offset)
            _offset = 0;

        // 读取全部新增字节，按 \n 切行（字节级推进，不受 Environment.NewLine 差异影响）。
        stream.Seek(_offset, SeekOrigin.Begin);
        var read = await stream.ReadAsync(Buffer, ct).ConfigureAwait(false);
        if (read <= 0)
            return;

        var text = Encoding.UTF8.GetString(Buffer, 0, read);
        var lines = text.Split('\n');
        // 末段无论是否带换行均为残留段（带=空串，不带=半行）：统一跳过且不计入 consumed。
        var trailingBytes = text.EndsWith('\n') ? 0 : Encoding.UTF8.GetByteCount(lines[^1]);
        var consumed = read - trailingBytes;

        for (var i = 0; i < lines.Length - 1; i++)
        {
            var line = lines[i].TrimEnd('\r'); // 兼容 CRLF。
            if (IsErrorLine(line))
                _matched.Writer.TryWrite(line);
        }

        _offset += consumed;
    }

    /// <summary>常驻轮询（PeriodicTimer 驱动；生产入口）。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            await PumpOnceAsync(ct).ConfigureAwait(false);
    }

    /// <summary>非阻塞取出当前缓冲的全部匹配行（消费端：告警/诊断入口）。</summary>
    public IReadOnlyList<string> DrainMatched()
    {
        var list = new List<string>();
        while (_matched.Reader.TryRead(out var line))
            list.Add(line);
        return list;
    }

    // 错误模式匹配：任一模式大小写不敏感包含即命中。
    private bool IsErrorLine(string line)
    {
        foreach (var pattern in _patterns)
        {
            if (line.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
