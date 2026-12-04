using System.Collections.Concurrent;
using FlyEnv.Core.Concurrency;

namespace FlyEnv.Infrastructure.Concurrency;

/// <summary>
/// 键控锁实现（开发文档 I8 / 编程规范 §7 FLY1007）。
/// 按 key 串行化同资源操作（如 ModuleQueues 按 ModuleFlag）。
/// 注意：锁获取为异步（WaitAsync(ct)），禁止 lock 跨 await。
/// </summary>
public sealed class KeyedLock : IKeyedLock
{
    // 决策：以锁保护字典（同步，不跨 await）；信号量本身异步。
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _semaphores = new();

    /// <inheritdoc />
    public async ValueTask<IDisposable> AcquireAsync(string key, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException(InfrastructureStrings.KeyEmpty, nameof(key));

        var semaphore = _semaphores.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(semaphore);
    }

    // 释放器：Dispose 即释放信号量（using 模式）。
    private sealed class Releaser : IDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        public Releaser(SemaphoreSlim semaphore) => _semaphore = semaphore;
        public void Dispose() => _semaphore.Release();
    }
}
