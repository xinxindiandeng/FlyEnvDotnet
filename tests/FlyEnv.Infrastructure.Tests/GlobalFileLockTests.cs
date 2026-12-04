using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Infrastructure.Concurrency;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 全局文件锁契约（I8 / FLY1010）。
/// 重点：跨进程/跨任务的互斥、可从任意线程释放、等待可被取消。
/// </summary>
public class GlobalFileLockTests : IDisposable
{
    // 锁实现刻意**不删锁文件**（删除与打开之间有竞态，见 GlobalFileLock 注释），
    // 生产里锁名是固定的（hosts / path），只会有几个文件；
    // 但测试用随机锁名，于是就变成"每跑一次留下一堆" —— 删的责任在这里。
    private readonly System.Collections.Generic.List<string> _names = new();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var name in _names)
        {
            try
            {
                var path = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), $"flyenv-{Environment.UserName}-{name}.lock");
                if (System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
            }
            catch (System.IO.IOException)
            {
                // 句柄晚释放：残留无害，不掩盖断言失败。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
        _names.Clear();
    }

    private string UniqueName()
    {
        var name = "flyenv-test-" + Guid.NewGuid().ToString("N");
        _names.Add(name);
        return name;
    }

    [Fact(DisplayName = "持锁期间第二个请求被阻塞，释放后立即获得")]
    public async Task SecondAcquire_WaitsUntilReleased()
    {
        var sut = new GlobalFileLock();
        var name = UniqueName();

        var first = await sut.AcquireAsync(name, CancellationToken.None);
        var secondTask = sut.AcquireAsync(name, CancellationToken.None);

        // 100ms 内不应拿到（被第一个持有）。
        var raced = await Task.WhenAny(secondTask, Task.Delay(100));
        raced.Should().NotBeSameAs(secondTask, "锁仍被第一个持有，第二个请求应还在等待");
        secondTask.IsCompleted.Should().BeFalse();

        first.Dispose();

        var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(5));
        second.Dispose();
    }

    [Fact(DisplayName = "等待中被取消 → OperationCanceledException（不无限挂起）")]
    public async Task WaitingCancellation_Throws()
    {
        var sut = new GlobalFileLock();
        var name = UniqueName();

        var holder = await sut.AcquireAsync(name, CancellationToken.None);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

            var act = async () => await sut.AcquireAsync(name, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            holder.Dispose();
        }
    }

    [Fact(DisplayName = "释放后可从另一个线程再次获取（不绑线程）")]
    public async Task ReleaseThenAcquireOnAnotherThread_Works()
    {
        var sut = new GlobalFileLock();
        var name = UniqueName();

        var first = await sut.AcquireAsync(name, CancellationToken.None);

        // 在别的线程释放——Mutex 方案在这里会抛 ApplicationException。
        await Task.Run(first.Dispose);

        var again = await sut.AcquireAsync(name, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        again.Dispose();
    }

    [Fact(DisplayName = "空锁名 → ArgumentException")]
    public async Task EmptyName_Throws()
    {
        var sut = new GlobalFileLock();

        var act = async () => await sut.AcquireAsync(string.Empty, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact(DisplayName = "不同名字互不影响（可同时持有）")]
    public async Task DifferentNames_DoNotBlockEachOther()
    {
        var sut = new GlobalFileLock();

        var a = await sut.AcquireAsync(UniqueName(), CancellationToken.None);
        var b = await sut.AcquireAsync(UniqueName(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));

        a.Dispose();
        b.Dispose();
    }
}
