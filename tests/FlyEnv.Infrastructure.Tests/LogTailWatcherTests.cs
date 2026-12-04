using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Infrastructure.Monitoring;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// LogTailWatcher 测试（I6 / P4 步骤 1）。
/// 覆盖：首见跳过存量 + 增量匹配 + 背压 DropOldest（容量满丢最旧）。
/// </summary>
public class LogTailWatcherTests
{
    [Fact(DisplayName = "tail：首见跳过存量，追加新错误行 → 仅新行被匹配")]
    public async Task PumpOnce_SkipsExisting_TailsIncrement()
    {
        var file = Path.Combine(Path.GetTempPath(), "flyenv-tail-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            // 存量：包含错误行（应被跳过，只看新增）。
            await File.WriteAllTextAsync(file, "old error line\n");
            var watcher = new LogTailWatcher(file);

            // 第一次 Pump：只登记 offset，不产出。
            await watcher.PumpOnceAsync(CancellationToken.None);
            watcher.DrainMatched().Should().BeEmpty();

            // 追加：1 错误行 + 1 普通行。
            await File.AppendAllTextAsync(file, "new FATAL: boom\ninfo: ok\n");
            await watcher.PumpOnceAsync(CancellationToken.None);

            var matched = watcher.DrainMatched();
            matched.Should().ContainSingle();
            matched[0].Should().Contain("FATAL");
        }
        finally { TryDelete(file); }
    }

    [Fact(DisplayName = "tail：无错误模式命中 → 空产出")]
    public async Task PumpOnce_CleanLog_NoMatch()
    {
        var file = Path.Combine(Path.GetTempPath(), "flyenv-tail-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            await File.WriteAllTextAsync(file, "started\nready\n");
            var watcher = new LogTailWatcher(file);
            await watcher.PumpOnceAsync(CancellationToken.None);

            await File.AppendAllTextAsync(file, "request served\n200 OK\n");
            await watcher.PumpOnceAsync(CancellationToken.None);

            watcher.DrainMatched().Should().BeEmpty();
        }
        finally { TryDelete(file); }
    }

    [Fact(DisplayName = "背压：容量满 → DropOldest 保留最新")]
    public async Task Bounded_Overflow_DropsOldest()
    {
        var file = Path.Combine(Path.GetTempPath(), "flyenv-tail-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            await File.WriteAllTextAsync(file, "seed\n");
            var watcher = new LogTailWatcher(file, capacity: 2);
            await watcher.PumpOnceAsync(CancellationToken.None);

            // 追加 4 个错误行 > 容量 2 → 保留最新 2 条。
            await File.AppendAllTextAsync(file, "error 1\nerror 2\nerror 3\nerror 4\n");
            await watcher.PumpOnceAsync(CancellationToken.None);

            var matched = watcher.DrainMatched();
            matched.Should().HaveCount(2);
            matched.Should().Contain("error 3").And.Contain("error 4");
        }
        finally { TryDelete(file); }
    }

    // 清理临时文件（失败不阻断）。
    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
    }
}
