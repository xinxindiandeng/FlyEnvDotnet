using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 下载进度适配器：把后台线程按块上报的高频进度**合并**后投递到 UI 线程。
/// <para>
/// 一次解决两个真实问题：
/// ① **线程**：<c>DownloadService</c> 在后台线程每 80 KB 回调一次（<c>ConfigureAwait(false)</c>），
///    直接改绑定属性等于从非 UI 线程触发控件更新——Avalonia 不保证这种用法安全。
/// ② **频率**：100 MB 的包约 1250 次回调，逐次投递会把消息泵刷满，
///    进度条反而更卡；这里只保留最新一份快照，投递一次。
/// </para>
/// <para>
/// 构造时捕获 <see cref="SynchronizationContext"/>：View 在 UI 线程构造 VM，拿到的是 Avalonia 的上下文；
/// 单元测试线程没有上下文（或与调用线程同一个），此时**同步应用**，断言仍然是即时的。
/// 这个分支不是"测试专用后门"——它同时保证了「同线程调用不必绕一圈消息泵」。
/// </para>
/// </summary>
internal sealed class CoalescingProgress : IProgress<DownloadProgress>
{
    private readonly Action<DownloadProgress> _apply;
    private readonly SynchronizationContext? _context;
    private readonly object _gate = new();
    private DownloadProgress? _pending;
    private bool _scheduled;

    /// <summary>构造适配器。</summary>
    /// <param name="apply">在 UI 线程执行的应用动作（改绑定属性）。</param>
    public CoalescingProgress(Action<DownloadProgress> apply)
        : this(apply, SynchronizationContext.Current)
    {
    }

    // 测试缝：显式给上下文，避免测试去改线程的 ambient 上下文（那会让 await 续体也排进一个没人泵的队列）。
    internal CoalescingProgress(Action<DownloadProgress> apply, SynchronizationContext? context)
    {
        _apply = apply;
        _context = context;
    }

    /// <inheritdoc />
    public void Report(DownloadProgress value)
    {
        // 同线程（或没有上下文）：直接应用，省一次投递。
        if (_context is null || ReferenceEquals(_context, SynchronizationContext.Current))
        {
            _apply(value);
            return;
        }

        lock (_gate)
        {
            _pending = value;
            if (_scheduled)
                return; // 已排队：新快照覆盖旧快照，不必再排一次
            _scheduled = true;
        }

        _context.Post(static state => ((CoalescingProgress)state!).Drain(), this);
    }

    // 把排队期间累积的快照一次性应用掉；期间来的新快照会继续循环，不会丢最后一次。
    private void Drain()
    {
        while (true)
        {
            DownloadProgress? next;
            lock (_gate)
            {
                next = _pending;
                _pending = null;
                if (next is null)
                {
                    // 先清标志再返回：此后到来的快照会重新排队（顺序反了会丢掉最后一次 "Completed"）。
                    _scheduled = false;
                    return;
                }
            }

            _apply(next);
        }
    }
}
