using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Monitoring;
using FlyEnv.Infrastructure.Monitoring;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// RingBufferMetricsStore 测试（I6 / P4 步骤 1）。
/// 覆盖：容量逐出（保留最新）、Slice 回看窗口过滤、按模块过滤。
/// </summary>
public class RingBufferMetricsStoreTests
{
    [Fact(DisplayName = "环形缓冲：超容量 → 逐出最旧保留最新")]
    public void Append_Overflow_EvictsOldest()
    {
        var store = new RingBufferMetricsStore(capacity: 3);
        var flag = new ModuleFlag("nginx");

        for (var i = 1; i <= 5; i++)
        {
            store.Append(new MetricsSample
            {
                Flag = flag,
                Metrics = new ServiceMetrics { RssBytes = i },
                At = DateTimeOffset.UtcNow.AddMinutes(i),
            });
        }

        store.Count.Should().Be(3);
        var slice = store.Slice(TimeSpan.FromHours(1));
        slice.Select(s => s.Metrics.RssBytes).Should().ContainInOrder(3L, 4L, 5L);
    }

    [Fact(DisplayName = "Slice：回看窗口过滤旧采样 + 按模块隔离")]
    public void Slice_FiltersByLookbackAndFlag()
    {
        var store = new RingBufferMetricsStore();
        var nginx = new ModuleFlag("nginx");
        var mysql = new ModuleFlag("mysql");
        var now = DateTimeOffset.UtcNow;

        // nginx：5 分钟前 + 刚刚；mysql：刚觉（另一模块）。
        store.Append(new MetricsSample { Flag = nginx, At = now.AddMinutes(-5), Metrics = new() { RssBytes = 100 } });
        store.Append(new MetricsSample { Flag = nginx, At = now, Metrics = new() { RssBytes = 200 } });
        store.Append(new MetricsSample { Flag = mysql, At = now, Metrics = new() { RssBytes = 300 } });

        // 1 分钟回看：只含「刚刚」两条。
        store.Slice(TimeSpan.FromMinutes(1)).Should().HaveCount(2);

        // nginx 内存曲线：仅本模块 2 条（含 5 分钟前那条）。
        var nginxSeries = store.Slice(nginx, TimeSpan.FromHours(1));
        nginxSeries.Should().HaveCount(2);
        nginxSeries.Should().OnlyContain(s => s.Flag.Equals(nginx));
    }
}
