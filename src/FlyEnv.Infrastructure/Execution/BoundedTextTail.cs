namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 有界文本尾巴：只保留最近写入的 N 个字符（线程安全的追加/读取）。
/// </summary>
/// <remarks>
/// 存在的理由是一次实测：在 CI 上 <c>service start nginx</c> 报「启动后立即退出（进程未保持运行）」，
/// 而 nginx 自己已经把 <c>[emerg] bind() to [::]:50359 failed</c> 打进 stderr —— 那行字被排空任务
/// 丢掉了，于是「失败」成立、「原因」蒸发，排查只能靠猜。
/// <para>
/// 为什么有界而不是全留：php-cgi / mysqld 的 stderr 可能很啰嗦，
/// 而秒退时真正有用的是最后几句；无界收集等于用内存换一堆没人看的输出。
/// </para>
/// <para>
/// 为什么不是回调：排空任务在后台线程按 4 KiB 块读，回调会让调用方被迫处理分片与线程问题；
/// 给一个「随时读、读到的就是最近一段」的对象，调用方在需要时取一次即可。
/// </para>
/// <para>
/// <b>实现是固定容量的环形缓冲区</b>（构造时一次分配 <c>capacity</c> 个 char，之后 Append 零分配）：
/// 早先版本用 <see cref="System.Text.StringBuilder"/> 攒到两倍再 <c>Remove(0, …)</c>，
/// 非功能审计实测追加 4MB 文本会产生 8.4MB 托管分配（Remove 搬移触发内部块重建）——
/// 日志尾巴是高频路径，改成环形缓冲后追加阶段不再分配，Read 只在取结果时分配一个字符串。
/// </para>
/// </remarks>
public sealed class BoundedTextTail
{
    private readonly int _capacity;
    private readonly char[] _buffer;
    private readonly Lock _gate = new();
    private int _start;   // 最旧字符在环形缓冲区中的下标
    private int _length;  // 当前保留的字符数（<= _capacity）

    /// <summary>构造一个有界尾巴。</summary>
    /// <param name="capacity">保留的字符数上限（&gt; 0）。</param>
    public BoundedTextTail(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _buffer = new char[capacity];
    }

    /// <summary>容量（保留的字符数上限）。</summary>
    public int Capacity => _capacity;

    /// <summary>追加一段文本；超出容量时丢弃最旧的部分。</summary>
    /// <param name="chunk">文本片段。</param>
    public void Append(ReadOnlySpan<char> chunk)
    {
        if (chunk.IsEmpty)
            return;

        lock (_gate)
        {
            // 单次写入就超过容量：只留这段文本的最后 capacity 个字符。
            if (chunk.Length >= _capacity)
            {
                chunk = chunk[^_capacity..];
                _start = 0;
                _length = 0;
            }
            else if (_length + chunk.Length > _capacity)
            {
                // 丢掉最旧的 drop 个字符：窗口起点前移（环形取模）。
                var drop = _length + chunk.Length - _capacity;
                _start = (_start + drop) % _capacity;
                _length -= drop;
            }

            // 写到当前尾部；跨过缓冲区末端时回绕到开头继续写。
            var tail = (_start + _length) % _capacity;
            var first = Math.Min(chunk.Length, _capacity - tail);
            chunk[..first].CopyTo(_buffer.AsSpan(tail, first));
            if (first < chunk.Length)
                chunk[first..].CopyTo(_buffer);
            _length += chunk.Length;
        }
    }

    /// <summary>读取当前内容（最多 capacity 个字符；未写入过则为空串）。</summary>
    /// <returns>尾巴文本。</returns>
    public string Read()
    {
        lock (_gate)
        {
            if (_length == 0)
                return string.Empty;
            if (_start + _length <= _capacity)
                return new string(_buffer, _start, _length);

            // 回绕：结果由 [start..capacity) + [0..剩余) 两段拼成。
            var first = _capacity - _start;
            return string.Concat(
                _buffer.AsSpan(_start, first),
                _buffer.AsSpan(0, _length - first));
        }
    }

    /// <inheritdoc />
    public override string ToString() => Read();
}
