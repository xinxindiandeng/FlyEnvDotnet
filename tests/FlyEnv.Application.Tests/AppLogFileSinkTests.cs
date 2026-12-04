using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using FlyEnv.Application.Logging;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// app.log 轮转契约：单文件超上限即顺移，份数有上限。
/// 早先不轮转，长期运行后日志无限增长（磁盘 + 日志页读取成本都随之上涨）。
/// </summary>
public class AppLogFileSinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flyenv-applog-" + Guid.NewGuid().ToString("N"));

    public AppLogFileSinkTests() => Directory.CreateDirectory(_dir);

    [Fact(DisplayName = "超过单文件上限 → 顺移为 .1/.2，份数不超过上限")]
    public void Emit_ExceedingLimit_RotatesAndCapsFileCount()
    {
        var path = Path.Combine(_dir, "app.log");
        var sink = new LoggingBootstrapper.AppLogFileSink(path, maxBytes: 200, maxFiles: 3);

        for (var i = 0; i < 20; i++)
            sink.Emit($"line-{i:D2}-" + new string('x', 40) + System.Environment.NewLine);

        File.Exists(path).Should().BeTrue("当前文件必须存在");
        File.Exists(path + ".1").Should().BeTrue();
        File.Exists(path + ".2").Should().BeTrue();
        File.Exists(path + ".3").Should().BeFalse("maxFiles=3 表示只保留 app.log + 2 份历史");

        // 最新内容一定在 app.log 里。
        File.ReadAllText(path).Should().Contain("line-19");
        // 最老的内容已被丢弃（不在任何一份里）。
        var all = new[] { path, path + ".1", path + ".2" }.Select(File.ReadAllText).ToArray();
        all.Should().NotContain(t => t.Contains("line-00", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "单份上限：轮转后每个文件都不超过上限（允许最后一次追加略超）")]
    public void Emit_RotatedFiles_StayNearLimit()
    {
        var path = Path.Combine(_dir, "app.log");
        const long limit = 500;
        var sink = new LoggingBootstrapper.AppLogFileSink(path, maxBytes: limit, maxFiles: 4);

        for (var i = 0; i < 100; i++)
            sink.Emit(new string('y', 30) + i + System.Environment.NewLine);

        foreach (var file in new[] { path, path + ".1", path + ".2", path + ".3" })
        {
            if (File.Exists(file))
                new FileInfo(file).Length.Should().BeLessThan(limit + 64, "轮转后不应显著超过上限");
        }
    }

    [Fact(DisplayName = "maxFiles=1 → 只清空当前文件，不产生历史份")]
    public void Emit_SingleFileMode_TruncatesInsteadOfRotating()
    {
        var path = Path.Combine(_dir, "app.log");
        var sink = new LoggingBootstrapper.AppLogFileSink(path, maxBytes: 100, maxFiles: 1);

        for (var i = 0; i < 10; i++)
            sink.Emit(new string('z', 40) + System.Environment.NewLine);

        File.Exists(path + ".1").Should().BeFalse();
        new FileInfo(path).Length.Should().BeLessThan(100 + 64);
    }

    [Fact(DisplayName = "目录不可写 → 静默降级不抛（日志故障不影响主流程）")]
    public void Emit_UnwritablePath_DoesNotThrow()
    {
        var sink = new LoggingBootstrapper.AppLogFileSink(
            Path.Combine(_dir, "no-such-dir", "app.log"), maxBytes: 100, maxFiles: 2);

        var act = () => sink.Emit("x" + System.Environment.NewLine);

        act.Should().NotThrow();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception) { /* 忽略清理异常 */ }
    }
}
