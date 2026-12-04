using System;
using System.IO;
using FluentAssertions;
using FlyEnv.Ui.ViewModels;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 全局日志中心：尾部读取契约。
/// 重点不是"能读"，而是**大文件下只读尾部窗口**——早先用 File.ReadAllLines 整文件读，
/// 几十 MB 的 app.log 每 2 秒在 UI 线程复制一遍，界面会周期性卡死。
/// </summary>
public class GlobalLogViewModelTests : IDisposable
{
    private readonly string _dir;

    public GlobalLogViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "flyenv-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_dir, "app"));
    }

    [Fact(DisplayName = "大日志：只取末尾 N 行，早期行不出现")]
    public void Refresh_LargeFile_ReturnsOnlyTail()
    {
        var path = Path.Combine(_dir, "app", "app.log");
        using (var writer = new StreamWriter(path, append: false))
        {
            // 50,000 行 × ~40 字符 ≈ 2 MB，远超尾部窗口。
            for (var i = 0; i < 50_000; i++)
                writer.WriteLine($"10:00:00 [INFO] line-{i:D6}-0123456789012345");
        }

        var vm = new GlobalLogViewModel(_dir, ["app"]);

        vm.Refresh();

        vm.Lines.Should().HaveCount(200, "默认 tail 行数");
        vm.Lines.Should().Contain(l => l.Text.Contains("line-049999", StringComparison.Ordinal), "最新行必须在");
        vm.Lines.Should().NotContain(l => l.Text.Contains("line-000000", StringComparison.Ordinal), "最老行应被窗口排除");
        // 时间/级别解析仍要正确（截断读取不能破坏行格式）。
        vm.Lines[0].Level.Should().Be("INFO");
        vm.Lines[0].At.Should().Be("10:00:00");
    }

    [Fact(DisplayName = "空文件/不存在目录：不抛、状态正常")]
    public void Refresh_EmptyOrMissing_DoesNotThrow()
    {
        File.WriteAllText(Path.Combine(_dir, "app", "app.log"), string.Empty);
        var vm = new GlobalLogViewModel(_dir, ["app", "not-exist"]);

        var act = () => vm.Refresh();

        act.Should().NotThrow();
        vm.Lines.Should().BeEmpty();
    }

    [Fact(DisplayName = "尾部窗口从文件中段开始时，首行半行被丢弃")]
    public void Refresh_PartialFirstLine_IsDropped()
    {
        var path = Path.Combine(_dir, "app", "app.log");
        // 先塞满超过窗口的内容，保证读取起点落在某行中间。
        var filler = new string('f', 300 * 1024);
        File.WriteAllText(path, filler + "\n10:00:00 [WARN] tail-line\n");

        var vm = new GlobalLogViewModel(_dir, ["app"]);
        vm.Refresh();

        vm.Lines.Should().Contain(l => l.Text == "tail-line");
        vm.Lines.Should().NotContain(l => l.Text.StartsWith("ffff", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception) { /* 忽略清理异常 */ }
    }
}
