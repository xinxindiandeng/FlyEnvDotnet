using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// <see cref="BoundedTextTail"/> 契约：保留最近内容、超界丢旧、并发追加不丢结构。
/// 它存在的唯一目的是「秒退时把子进程最后几句话带出来」，所以判据是
/// **尾巴里留下的是最后那段**，而不是「有内容」。
/// </summary>
public class BoundedTextTailTests
{
    [Fact(DisplayName = "未写入 → 读出来是空串（不是 null）")]
    public void Read_NothingAppended_ReturnsEmpty()
    {
        new BoundedTextTail(16).Read().Should().BeEmpty();
    }

    [Fact(DisplayName = "总长未超容量 → 原样保留")]
    public void Read_WithinCapacity_ReturnsEverything()
    {
        var tail = new BoundedTextTail(64);
        tail.Append("nginx: [emerg] ".AsSpan());
        tail.Append("bind() to [::]:50359 failed".AsSpan());

        tail.Read().Should().Be("nginx: [emerg] bind() to [::]:50359 failed");
    }

    [Fact(DisplayName = "超出容量 → 丢掉最旧的，最新的一定还在")]
    public void Read_OverCapacity_KeepsNewest()
    {
        var tail = new BoundedTextTail(32);
        for (var i = 0; i < 200; i++)
            tail.Append($"line-{i:D3};".AsSpan());

        var text = tail.Read();
        // 允许略多于容量（攒到两倍才裁剪），但绝不能超过两倍。
        text.Length.Should().BeLessThanOrEqualTo(64);
        text.Should().Contain("line-199;", "最新写入的那段必须还在——它才是失败原因");
        text.Should().NotContain("line-000;", "最旧的应当已被丢弃");
    }

    [Fact(DisplayName = "多线程追加 → 不抛异常、不产生乱序插入")]
    public async Task Append_ConcurrentWriters_DoesNotCorrupt()
    {
        var tail = new BoundedTextTail(4096);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 500; i++)
                tail.Append($"w{worker}-{i};".AsSpan());
        }))).ConfigureAwait(true);

        var text = tail.Read();
        text.Length.Should().BeLessThanOrEqualTo(8192);
        // 每段都应是完整的 "w<worker>-<i>;"：拼接错位会留下半截片段。
        // 首个片段可能被「丢旧」裁掉前半截，属于约定行为，跳过它。
        text.Split(';', System.StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Should().OnlyContain(segment => segment.StartsWith('w') && segment.Contains('-'));
    }
}
