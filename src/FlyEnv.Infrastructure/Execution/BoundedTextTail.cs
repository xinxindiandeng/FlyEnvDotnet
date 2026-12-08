using System.Text;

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
/// </remarks>
public sealed class BoundedTextTail
{
    private readonly int _capacity;
    private readonly StringBuilder _buffer;
    private readonly Lock _gate = new();

    /// <summary>构造一个有界尾巴。</summary>
    /// <param name="capacity">保留的字符数上限（&gt; 0）。</param>
    public BoundedTextTail(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _buffer = new StringBuilder(capacity);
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
            _buffer.Append(chunk);

            // 攒到容量的两倍再一次性裁剪：每块都 Remove(0, …) 会退化成 O(n²) 的搬移。
            if (_buffer.Length > _capacity * 2)
                _buffer.Remove(0, _buffer.Length - _capacity);
        }
    }

    /// <summary>读取当前内容（可能略多于容量，但不超过两倍；调用方按需截断）。</summary>
    /// <returns>尾巴文本（未写入过则为空串）。</returns>
    public string Read()
    {
        lock (_gate)
            return _buffer.ToString();
    }

    /// <inheritdoc />
    public override string ToString() => Read();
}
