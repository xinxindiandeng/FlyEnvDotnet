using System.IO;
using FluentAssertions;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Cron;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 定时任务服务：到期判定（注入时钟）、执行与结果回写、日志落盘、重叠保护、CRUD 持久化。
/// 执行器为桩（不真起进程），时钟为可变委托（推进时间驱动到期）。
/// </summary>
public class CronServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flyenv-cron-svc-" + Guid.NewGuid().ToString("n"));
    private DateTimeOffset _now = new(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(8));

    public CronServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 清理失败不影响断言。
        }
    }

    private CronService Build(FakeExecutor executor)
        => new(Path.Combine(_dir, "cron-jobs.json"), Path.Combine(_dir, "logs"),
            executor, new BackgroundTaskRegistry(), () => _now);

    [Fact(DisplayName = "到期执行：写入退出码/次数/下次时间，并落盘输出日志")]
    public async Task RunDue_executes_and_records()
    {
        var executor = new FakeExecutor { Result = new CommandResult { ExitCode = 0, StandardOutput = "hello" } };
        var service = Build(executor);
        service.Add("打招呼", "echo hello", "* * * * *", enabled: true);

        // 加完的下次执行是「下一分钟」，推进 61 秒即到期。
        _now = _now.AddSeconds(61);
        var executed = await service.RunDueAsync(CancellationToken.None);

        executed.Should().Be(1);
        executor.LastRequest!.FileName.Should().Be("echo");
        executor.LastRequest.Arguments.Should().Equal("hello");

        var task = service.Tasks[0];
        task.LastExitCode.Should().Be(0);
        task.RunCount.Should().Be(1);
        task.LastError.Should().BeNull();
        task.NextRunAt.Should().BeAfter(_now);

        var log = service.ReadOutput(task.Id);
        log.Should().Contain("exit=0").And.Contain("hello");
    }

    [Fact(DisplayName = "到期执行：未到期不执行；停用任务永不执行")]
    public async Task RunDue_skips_not_due_and_disabled()
    {
        var executor = new FakeExecutor();
        var service = Build(executor);
        var enabled = service.Add("a", "echo a", "0 0 * * *", enabled: true);
        service.Add("b", "echo b", "* * * * *", enabled: false);

        var executed = await service.RunDueAsync(CancellationToken.None);

        executed.Should().Be(0);
        executor.RunCount.Should().Be(0);
        service.Find(enabled.Id)!.NextRunAt.Should().BeAfter(_now);
    }

    [Fact(DisplayName = "执行失败：非零退出码写入错误文本，仍记录次数")]
    public async Task RunDue_records_failure()
    {
        var executor = new FakeExecutor { Result = new CommandResult { ExitCode = 3, StandardError = "boom" } };
        var service = Build(executor);
        var task = service.Add("fail", "false", "* * * * *", enabled: true);

        _now = _now.AddSeconds(61);
        await service.RunDueAsync(CancellationToken.None);

        var stored = service.Find(task.Id)!;
        stored.LastExitCode.Should().Be(3);
        stored.LastError.Should().Contain("exit 3");
        stored.RunCount.Should().Be(1);
        service.ReadOutput(task.Id).Should().Contain("boom");
    }

    [Fact(DisplayName = "重叠保护：同一任务执行中再次触发被跳过")]
    public async Task RunNow_skips_when_previous_run_in_progress()
    {
        var gate = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new FakeExecutor { Gate = gate };
        var service = Build(executor);
        var task = service.Add("slow", "sleep 10", "* * * * *", enabled: true);

        var first = service.RunNowAsync(task.Id, CancellationToken.None);
        await WaitUntilAsync(() => executor.RunCount == 1);

        var second = await service.RunNowAsync(task.Id, CancellationToken.None);
        second.Executed.Should().BeFalse();
        second.Error.Should().Contain("跳过");

        gate.SetResult(new CommandResult { ExitCode = 0 });
        (await first).Executed.Should().BeTrue();
    }

    [Fact(DisplayName = "立即执行：不受到期时间限制")]
    public async Task RunNow_ignores_schedule()
    {
        var executor = new FakeExecutor();
        var service = Build(executor);
        var task = service.Add("a", "echo a", "0 0 1 1 *", enabled: true);

        var result = await service.RunNowAsync(task.Id, CancellationToken.None);

        result.Executed.Should().BeTrue();
        result.ExitCode.Should().Be(0);
        executor.RunCount.Should().Be(1);
    }

    [Fact(DisplayName = "CRUD：新增/修改/启停/删除均落盘")]
    public void Crud_persists()
    {
        var service = Build(new FakeExecutor());
        var task = service.Add("原名", "echo 1", "*/5 * * * *", enabled: true);

        service.Update(task.Id, "新名", "echo 2", "*/10 * * * *", enabled: false).Should().BeTrue();
        service.SetEnabled(task.Id, true).Should().BeTrue();

        var reloaded = new CronService(Path.Combine(_dir, "cron-jobs.json"), Path.Combine(_dir, "logs"),
            new FakeExecutor(), new BackgroundTaskRegistry(), () => _now);
        reloaded.Load();

        var stored = reloaded.Tasks.Should().ContainSingle().Subject;
        stored.Name.Should().Be("新名");
        stored.Command.Should().Be("echo 2");
        stored.Schedule.Should().Be("*/10 * * * *");
        stored.Enabled.Should().BeTrue();

        service.Remove(task.Id).Should().BeTrue();
        service.Tasks.Should().BeEmpty();
    }

    [Fact(DisplayName = "校验：空命令/非法表达式在新增时被拒绝")]
    public void Add_validates_input()
    {
        var service = Build(new FakeExecutor());

        var empty = () => service.Add("x", "   ", "* * * * *", true);
        empty.Should().Throw<ArgumentException>().WithMessage("*命令*");

        var badSchedule = () => service.Add("x", "echo", "not cron", true);
        badSchedule.Should().Throw<ArgumentException>().WithMessage("*5 个字段*");
    }

    [Fact(DisplayName = "加载：按注入时钟重算下次执行，停用任务保持为空")]
    public void Load_recomputes_next_run_from_clock()
    {
        var path = Path.Combine(_dir, "cron-jobs.json");
        CronTaskStore.Save(path, new CronDocument
        {
            Tasks =
            [
                new CronTask { Id = "a", Command = "echo a", Schedule = "0 * * * *", Enabled = true },
                new CronTask { Id = "b", Command = "echo b", Schedule = "0 * * * *", Enabled = false },
            ],
        });

        var service = new CronService(path, Path.Combine(_dir, "logs"),
            new FakeExecutor(), new BackgroundTaskRegistry(), () => _now);
        service.Load();

        // _now = 2026-12-01 10:00 → 整点表达式的下次执行是 11:00。
        service.Find("a")!.NextRunAt.Should().Be(new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.FromHours(8)));
        service.Find("b")!.NextRunAt.Should().BeNull();
    }

    [Fact(DisplayName = "停用清空下次执行；启用重新计算")]
    public void SetEnabled_toggles_next_run()
    {
        var service = Build(new FakeExecutor());
        var task = service.Add("a", "echo a", "*/5 * * * *", enabled: true);

        service.SetEnabled(task.Id, false).Should().BeTrue();
        service.Find(task.Id)!.NextRunAt.Should().BeNull();

        service.SetEnabled(task.Id, true).Should().BeTrue();
        service.Find(task.Id)!.NextRunAt.Should().NotBeNull();
    }

    [Fact(DisplayName = "输出：清空日志后读取为空")]
    public async Task ClearOutput_removes_log()
    {
        var executor = new FakeExecutor { Result = new CommandResult { ExitCode = 0, StandardOutput = "x" } };
        var service = Build(executor);
        var task = service.Add("a", "echo a", "* * * * *", enabled: true);

        _now = _now.AddSeconds(61);
        await service.RunDueAsync(CancellationToken.None);
        service.ReadOutput(task.Id).Should().NotBeEmpty();

        service.ClearOutput(task.Id).Should().BeTrue();
        service.ReadOutput(task.Id).Should().BeEmpty();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        condition().Should().BeTrue("等待执行开始超时");
    }

    // 桩执行器：可配结果、可挂起（测重叠保护），记录请求。
    private sealed class FakeExecutor : ICommandExecutor
    {
        public CommandResult Result { get; set; } = new();
        public TaskCompletionSource<CommandResult>? Gate { get; set; }
        public CommandRequest? LastRequest { get; private set; }
        public int RunCount { get; private set; }

        public async Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
        {
            LastRequest = request;
            RunCount++;
            if (Gate is not null)
                return await Gate.Task.WaitAsync(ct).ConfigureAwait(false);
            return Result;
        }

        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct) => Task.FromResult(1);
        public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;
        public bool IsProcessAlive(int pid) => false;
        public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.CompletedTask;
        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();
    }
}
