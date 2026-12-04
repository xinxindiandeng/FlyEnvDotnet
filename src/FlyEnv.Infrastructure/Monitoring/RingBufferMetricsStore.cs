using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;

namespace FlyEnv.Infrastructure.Monitoring;

/// <summary>
/// 指标环形缓冲（开发文档 I6 / A7 MetricsRing）。
/// 最近 6h 分钟级采样（默认容量 360）；Append 逐出最旧；Slice(lookback) 按时间回看。
/// 不落盘（历史持久化可选在 I10，开发文档 I6 边界）。线程安全：lock 保护（写频低，锁竞争可忽略）。
/// </summary>
public sealed class RingBufferMetricsStore
{
    private readonly object _gate = new();
    private readonly Queue<MetricsSample> _samples;
    private readonly int _capacity;

    /// <summary>构造环形缓冲。</summary>
    /// <param name="capacity">容量（默认 360=6h×1/min）。</param>
    public RingBufferMetricsStore(int capacity = 360)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _samples = new Queue<MetricsSample>(capacity);
    }

    /// <summary>当前条数（诊断用）。</summary>
    public int Count
    {
        get { lock (_gate) return _samples.Count; }
    }

    /// <summary>写入采样；超容量逐出最旧。</summary>
    public void Append(MetricsSample sample)
    {
        lock (_gate)
        {
            _samples.Enqueue(sample);
            if (_samples.Count > _capacity)
                _samples.Dequeue();
        }
    }

    /// <summary>按回看窗口取全部模块的采样（升序）。</summary>
    public IReadOnlyList<MetricsSample> Slice(TimeSpan lookback)
    {
        var cutoff = DateTimeOffset.UtcNow - lookback;
        lock (_gate)
        {
            return _samples.Where(s => s.At >= cutoff).ToList();
        }
    }

    /// <summary>按模块取采样（内存曲线数据面，升序）。</summary>
    public IReadOnlyList<MetricsSample> Slice(ModuleFlag flag, TimeSpan lookback)
    {
        var cutoff = DateTimeOffset.UtcNow - lookback;
        lock (_gate)
        {
            return _samples.Where(s => s.Flag.Equals(flag) && s.At >= cutoff).ToList();
        }
    }
}
