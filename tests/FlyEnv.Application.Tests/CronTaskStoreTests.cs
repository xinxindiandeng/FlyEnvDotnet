using System.IO;
using System.Text.Json;
using FluentAssertions;
using FlyEnv.Application.Cron;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 定时任务持久化（cron-jobs.json）：归一化规则、缺失/损坏 fail-closed、往返、原子写。
/// </summary>
public class CronTaskStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact(DisplayName = "归一化：空标识补 GUID、名称取命令首行（不碰下次执行时间）")]
    public void Normalize_fills_defaults()
    {
        var document = new CronDocument
        {
            Tasks =
            [
                new CronTask { Id = string.Empty, Name = "  ", Command = "  echo hi  ", Schedule = "*/5 * * * *" },
            ],
        };

        var normalized = CronTaskStore.Normalize(document);

        normalized.Tasks.Should().ContainSingle();
        var task = normalized.Tasks[0];
        task.Id.Should().NotBeNullOrEmpty();
        task.Name.Should().Be("echo hi");
        task.Command.Should().Be("echo hi");
        task.NextRunAt.Should().BeNull("调度时间由 CronService 按注入时钟计算");
    }

    [Fact(DisplayName = "归一化：空命令条目被丢弃（不可执行）")]
    public void Normalize_drops_empty_commands()
    {
        var document = new CronDocument
        {
            Tasks =
            [
                new CronTask { Id = "a", Command = "   " },
                new CronTask { Id = "b", Command = "echo ok" },
            ],
        };

        var normalized = CronTaskStore.Normalize(document);

        normalized.Tasks.Should().ContainSingle();
        normalized.Tasks[0].Id.Should().Be("b");
    }

    [Fact(DisplayName = "归一化：重复标识被重新分配（不丢任务）")]
    public void Normalize_reassigns_duplicate_ids()
    {
        var document = new CronDocument
        {
            Tasks =
            [
                new CronTask { Id = "dup", Command = "a" },
                new CronTask { Id = "dup", Command = "b" },
            ],
        };

        var normalized = CronTaskStore.Normalize(document);

        normalized.Tasks.Should().HaveCount(2);
        normalized.Tasks.Select(t => t.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact(DisplayName = "归一化：表达式原样保留（不丢任务、不改写）")]
    public void Normalize_keeps_task_with_invalid_schedule()
    {
        var document = new CronDocument
        {
            Tasks = [new CronTask { Id = "x", Command = "echo", Schedule = "not a cron" }],
        };

        var normalized = CronTaskStore.Normalize(document);

        normalized.Tasks.Should().ContainSingle();
        normalized.Tasks[0].Schedule.Should().Be("not a cron");
    }

    [Fact(DisplayName = "归一化：返回副本，不改动入参实例")]
    public void Normalize_does_not_mutate_input()
    {
        var source = new CronTask { Id = "", Name = " ", Command = " echo ", Schedule = " * * * * * " };
        var document = new CronDocument { Tasks = [source] };

        CronTaskStore.Normalize(document);

        source.Id.Should().BeEmpty("入参实例不应被改写");
        source.Name.Should().Be(" ");
        source.Command.Should().Be(" echo ");
    }

    [Fact(DisplayName = "归一化：任务数超上限时截断")]
    public void Normalize_caps_task_count()
    {
        var document = new CronDocument
        {
            Tasks = Enumerable.Range(0, CronTaskStore.MaxTasks + 10)
                .Select(i => new CronTask { Id = "t" + i, Command = "echo " + i })
                .ToList(),
        };

        CronTaskStore.Normalize(document).Tasks.Should().HaveCount(CronTaskStore.MaxTasks);
    }

    [Fact(DisplayName = "加载：文件缺失返回空文档且不算错误")]
    public void Load_missing_file_returns_empty()
    {
        var result = CronTaskStore.Load(TempPath());

        result.FileExists.Should().BeFalse();
        result.Error.Should().BeEmpty();
        result.Document.Tasks.Should().BeEmpty();
    }

    [Fact(DisplayName = "加载：损坏 JSON 返回空文档 + 原因（不抛）")]
    public void Load_corrupt_file_fails_closed()
    {
        var path = TempPath();
        File.WriteAllText(path, "{ broken");

        var result = CronTaskStore.Load(path);

        result.FileExists.Should().BeTrue();
        result.Error.Should().Contain("invalid json");
        result.Document.Tasks.Should().BeEmpty();
    }

    [Fact(DisplayName = "保存后加载：任务字段完整往返")]
    public void SaveThenLoad_round_trips()
    {
        var path = TempPath();
        var document = new CronDocument
        {
            Tasks =
            [
                new CronTask
                {
                    Id = "t1",
                    Name = "备份",
                    Command = "tar -czf backup.tgz data",
                    Schedule = "0 2 * * *",
                    Enabled = true,
                    LastRunAt = Now,
                    LastExitCode = 0,
                    RunCount = 3,
                },
            ],
        };

        CronTaskStore.Save(path, document);
        var result = CronTaskStore.Load(path);

        result.Error.Should().BeEmpty();
        result.Document.Tasks.Should().ContainSingle();
        var task = result.Document.Tasks[0];
        task.Name.Should().Be("备份");
        task.Command.Should().Be("tar -czf backup.tgz data");
        task.Schedule.Should().Be("0 2 * * *");
        task.RunCount.Should().Be(3);
        task.LastExitCode.Should().Be(0);
    }

    [Fact(DisplayName = "保存：不留下 .tmp，第二次保存生成 .bak")]
    public void Save_is_atomic_and_keeps_backup()
    {
        var path = TempPath();

        CronTaskStore.Save(path, new CronDocument());
        File.Exists(path + ".tmp").Should().BeFalse();

        CronTaskStore.Save(path, new CronDocument
        {
            Tasks = [new CronTask { Id = "x", Command = "echo", Schedule = "* * * * *" }],
        });

        File.Exists(path + ".bak").Should().BeTrue();
        CronTaskStore.Load(path).Document.Tasks.Should().ContainSingle();
    }

    [Fact(DisplayName = "保存：落盘内容是归一化后的（不写空命令/空标识）")]
    public void Save_normalizes_before_write()
    {
        var path = TempPath();
        CronTaskStore.Save(path, new CronDocument
        {
            Tasks = [new CronTask { Id = "", Command = "echo hi" }],
        });

        using var parsed = JsonDocument.Parse(File.ReadAllText(path));
        var task = parsed.RootElement.GetProperty("tasks")[0];
        task.GetProperty("id").GetString().Should().NotBeNullOrEmpty();
        task.GetProperty("name").GetString().Should().Be("echo hi");
    }

    private string TempPath()
    {
        var path = Path.Combine(Path.GetTempPath(), "flyenv-cron-" + Guid.NewGuid().ToString("n") + ".json");
        _files.Add(path);
        return path;
    }

    // 本用例建的临时 JSON 文件：进 IDisposable 统一删（连 .bak / .tmp 一起）。
    private readonly List<string> _files = new();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var path in _files)
        {
            foreach (var suffix in new[] { string.Empty, ".bak", ".tmp" })
            {
                try
                {
                    if (File.Exists(path + suffix))
                        File.Delete(path + suffix);
                }
                catch (IOException)
                {
                    // 句柄晚释放：残留无害，不掩盖断言失败。
                }
                catch (UnauthorizedAccessException)
                {
                    // 同上。
                }
            }
        }
        _files.Clear();
    }
}
