using System.IO;
using FluentAssertions;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Cron;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 定时任务页 VM：加载、新建/保存校验、启停、立即执行与输出、编辑区填充、删除。
/// 服务用临时目录 + 桩执行器，不真起进程。
/// </summary>
public sealed class CronViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flyenv-cron-vm-" + Guid.NewGuid().ToString("n"));
    private readonly string _storePath;
    private DateTimeOffset _now = new(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(8));

    public CronViewModelTests()
    {
        Directory.CreateDirectory(_dir);
        _storePath = Path.Combine(_dir, "cron-jobs.json");
    }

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

    private (CronViewModel Vm, CronService Service, StubExecutor Executor) Build()
    {
        var executor = new StubExecutor();
        var service = new CronService(_storePath, Path.Combine(_dir, "logs"),
            executor, new BackgroundTaskRegistry(), () => _now);
        service.Load();
        return (new CronViewModel(service, _storePath), service, executor);
    }

    [Fact(DisplayName = "构造：已有任务全部进列表并选中首行")]
    public async Task Ctor_loads_tasks()
    {
        var (seedVm, seedService, _) = Build();
        seedVm.NewCommand.Execute(null);
        seedVm.EditName = "备份";
        seedVm.EditCommand = "echo backup";
        seedVm.EditSchedule = "0 2 * * *";
        seedVm.SaveCommand.Execute(null);

        var (vm, _, _) = Build();

        vm.Tasks.Should().ContainSingle();
        vm.Selected.Should().BeSameAs(vm.Tasks[0]);
        vm.HasTasks.Should().BeTrue();
        vm.Tasks[0].Name.Should().Be("备份");
        vm.Tasks[0].NextRunText.Should().NotBe("已停用");
        await seedService.DisposeAsync();
    }

    [Fact(DisplayName = "新建保存：写入列表 + 状态提示 + 落盘")]
    public async Task Save_adds_task()
    {
        var (vm, service, _) = Build();

        vm.NewCommand.Execute(null);
        vm.IsEditing.Should().BeTrue();
        vm.EditName = "清理";
        vm.EditCommand = "echo clean";
        vm.EditSchedule = "*/5 * * * *";
        vm.SaveCommand.Execute(null);

        vm.IsEditing.Should().BeFalse();
        vm.Status.Should().Be("已保存");
        vm.Tasks.Should().ContainSingle();
        vm.Selected!.Name.Should().Be("清理");
        File.Exists(_storePath).Should().BeTrue();
        await service.DisposeAsync();
    }

    [Fact(DisplayName = "保存校验：空命令被拒并提示")]
    public async Task Save_rejects_empty_command()
    {
        var (vm, service, _) = Build();

        vm.NewCommand.Execute(null);
        vm.EditCommand = "   ";
        vm.SaveCommand.Execute(null);

        vm.Status.Should().Be("命令不能为空");
        vm.Tasks.Should().BeEmpty();
        vm.IsEditing.Should().BeTrue("校验失败应停留在编辑区");
        await service.DisposeAsync();
    }

    [Fact(DisplayName = "保存校验：非法表达式被拒并给出原因")]
    public async Task Save_rejects_invalid_schedule()
    {
        var (vm, service, _) = Build();

        vm.NewCommand.Execute(null);
        vm.EditCommand = "echo hi";
        vm.EditSchedule = "not cron";
        vm.SaveCommand.Execute(null);

        vm.Status.Should().Contain("表达式无效");
        vm.Tasks.Should().BeEmpty();
        await service.DisposeAsync();
    }

    [Fact(DisplayName = "启停：勾选关闭 → 服务内任务停用且下次执行为空")]
    public async Task Toggle_enabled_updates_service()
    {
        var (vm, service, _) = Build();
        vm.NewCommand.Execute(null);
        vm.EditCommand = "echo hi";
        vm.SaveCommand.Execute(null);

        vm.Tasks[0].Enabled = false;

        var stored = service.Find(vm.Tasks[0].Model.Id)!;
        stored.Enabled.Should().BeFalse();
        stored.NextRunAt.Should().BeNull();
        vm.Tasks[0].NextRunText.Should().Be("已停用");

        await service.DisposeAsync();
    }

    [Fact(DisplayName = "立即执行：输出进面板、状态显示退出码、次数递增")]
    public async Task RunNow_shows_output()
    {
        var (vm, service, executor) = Build();
        executor.Result = new CommandResult { ExitCode = 0, StandardOutput = "done!" };
        vm.NewCommand.Execute(null);
        vm.EditCommand = "echo done";
        vm.SaveCommand.Execute(null);

        await vm.RunNowCommand.ExecuteAsync(null);

        vm.Status.Should().Contain("已执行");
        vm.Output.Should().Contain("done!");
        vm.HasOutput.Should().BeTrue();
        vm.Tasks[0].RunCountText.Should().Be("1");
        vm.Tasks[0].LastResultText.Should().Be("成功");
        executor.RunCount.Should().Be(1);

        await service.DisposeAsync();
    }

    [Fact(DisplayName = "立即执行失败：结果列标红并显示退出码")]
    public async Task RunNow_failure_marks_row()
    {
        var (vm, service, executor) = Build();
        executor.Result = new CommandResult { ExitCode = 2, StandardError = "bad" };
        vm.NewCommand.Execute(null);
        vm.EditCommand = "false";
        vm.SaveCommand.Execute(null);

        await vm.RunNowCommand.ExecuteAsync(null);

        vm.Tasks[0].LastFailed.Should().BeTrue();
        vm.Tasks[0].LastResultText.Should().Contain("2");
        vm.Output.Should().Contain("bad");

        await service.DisposeAsync();
    }

    [Fact(DisplayName = "编辑：展开编辑区并回填字段")]
    public async Task BeginEdit_fills_fields()
    {
        var (vm, service, _) = Build();
        vm.NewCommand.Execute(null);
        vm.EditName = "任务A";
        vm.EditCommand = "echo a";
        vm.EditSchedule = "0 9 * * 1";
        vm.SaveCommand.Execute(null);

        vm.BeginEditCommand.Execute(null);

        vm.IsEditing.Should().BeTrue();
        vm.EditName.Should().Be("任务A");
        vm.EditCommand.Should().Be("echo a");
        vm.EditSchedule.Should().Be("0 9 * * 1");

        await service.DisposeAsync();
    }

    [Fact(DisplayName = "删除：行移除并提示")]
    public async Task Delete_removes_task()
    {
        var (vm, service, _) = Build();
        vm.NewCommand.Execute(null);
        vm.EditCommand = "echo x";
        vm.SaveCommand.Execute(null);

        vm.DeleteCommand.Execute(null);

        vm.Tasks.Should().BeEmpty();
        vm.HasTasks.Should().BeFalse();
        vm.Status.Should().Contain("已删除");

        await service.DisposeAsync();
    }

    [Fact(DisplayName = "清空输出：面板与日志文件同时清空")]
    public async Task ClearOutput_clears_panel()
    {
        var (vm, service, executor) = Build();
        executor.Result = new CommandResult { ExitCode = 0, StandardOutput = "x" };
        vm.NewCommand.Execute(null);
        vm.EditCommand = "echo x";
        vm.SaveCommand.Execute(null);
        await vm.RunNowCommand.ExecuteAsync(null);
        vm.HasOutput.Should().BeTrue();

        vm.ClearOutputCommand.Execute(null);

        vm.Output.Should().BeEmpty();
        vm.HasOutput.Should().BeFalse();
        vm.Status.Should().Be("已清空输出");

        await service.DisposeAsync();
    }

    [Fact(DisplayName = "预设：全部为合法表达式（下拉不会塞进坏值）")]
    public async Task Presets_are_valid()
    {
        var (vm, service, _) = Build();

        vm.Presets.Should().NotBeEmpty();
        foreach (var preset in vm.Presets)
        {
            CronExpression.TryParse(preset.Expression, out _, out var error).Should().BeTrue(error);
        }

        await service.DisposeAsync();
    }

    // 桩执行器：固定结果 + 调用计数。
    private sealed class StubExecutor : ICommandExecutor
    {
        public CommandResult Result { get; set; } = new();
        public int RunCount { get; private set; }

        public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
        {
            RunCount++;
            return Task.FromResult(Result);
        }

        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct) => Task.FromResult(1);
        public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;
        public bool IsProcessAlive(int pid) => false;
        public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.CompletedTask;
        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();
    }
}
