namespace FlyEnv.Infrastructure.Concurrency;

/// <summary>
/// 全局文件锁契约（开发文档 I8 / 编程规范 §7 FLY1010）。
/// 用于跨进程互斥资源（hosts/PATH/端口）的协调。
/// </summary>
public interface IGlobalFileLock
{
    /// <summary>
    /// 获取命名全局锁（跨进程）。
    /// </summary>
    /// <param name="name">锁名（如 "hosts"）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>释放句柄。</returns>
    Task<IDisposable> AcquireAsync(string name, CancellationToken ct);
}

/// <summary>
/// 全局文件锁实现（I8 / FLY1010）。
/// </summary>
/// <remarks>
/// **为什么不用 Windows 命名 Mutex**（早先实现踩过的坑）：
/// <list type="number">
/// <item><c>Mutex</c> 有**线程亲和性**——本方法返回 <c>Task</c>，<c>await</c> 后续体通常在另一个线程，
/// <c>Dispose</c> 里的 <c>ReleaseMutex</c> 会抛 <c>ApplicationException</c>；</item>
/// <item><c>WaitOne</c> 只能同步阻塞，无法响应 <see cref="CancellationToken"/>；</item>
/// <item>持锁进程崩溃时残留的"被放弃的互斥体"需要额外处理 <c>AbandonedMutexException</c>。</item>
/// </list>
/// 因此统一用**独占文件句柄**（<see cref="FileShare.None"/>）实现：跨进程互斥、不绑线程、
/// 进程退出即自动释放（无残留锁），且能按 <paramref name="ct"/> 退出等待。
/// </remarks>
public sealed class GlobalFileLock : IGlobalFileLock
{
    // 抢占重试间隔：足够短以免用户感知等待，足够长以免空转。
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    /// <inheritdoc />
    public async Task<IDisposable> AcquireAsync(string name, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(name))
            throw new ArgumentException(InfrastructureStrings.LockNameEmpty, nameof(name));

        var lockPath = LockFilePath(name);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // FileShare.None：同一时刻只有一个句柄能打开（Windows 与 Unix 均映射为排他锁）。
                // FileOptions.DeleteOnClose 会让文件在释放时消失，但并发重开有竞态，故保留文件本身。
                var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new FileReleaser(stream);
            }
            catch (IOException)
            {
                // 已被其它持有者独占：等待后重试（尊重取消）。
                await Task.Delay(RetryDelay, ct).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                // 锁文件属主不同（多用户机器）：无法参与同一把锁，按"稍后重试"处理。
                await Task.Delay(RetryDelay, ct).ConfigureAwait(false);
            }
        }
    }

    // 锁文件放临时目录；名字里带用户名，避免多用户机器上因权限不同而互相卡死。
    private static string LockFilePath(string name)
    {
        var safe = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
            safe.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');

        return Path.Combine(Path.GetTempPath(), $"flyenv-{Environment.UserName}-{safe}.lock");
    }

    private sealed class FileReleaser : IDisposable
    {
        private readonly FileStream _stream;
        public FileReleaser(FileStream stream) => _stream = stream;

        public void Dispose()
        {
            // 释放句柄即释放锁（Dispose 可从任意线程调用）。
            _stream.Dispose();
        }
    }
}
