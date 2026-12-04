using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Registry;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 自定义模块运行时与目录注册：
/// 一次性执行走 RunAsync（捕获输出）、服务走 SpawnTree/KillTree（按 PID 杀树）、
/// 互斥模式先停其他项、目录经 RegisterExtension 进入注册表且与官方同名者跳过。
/// </summary>
public class CustomerModuleRuntimeTests : IDisposable
{
    // 本用例建的临时 PID 目录：进 IDisposable 统一删。
    // 以前只建不删 —— pid 文件会被 StopService 删掉，但**父目录没人管**，
    // 于是 %TEMP% 里攒了一堆空壳 flyenv-pid-*（2026-12-03 实测清出 62 个）。
    private readonly List<string> _dirs = new();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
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
        _dirs.Clear();
    }

    // PID 文件路径：目录登记后由 Dispose 删除。
    private string NewPidPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "flyenv-pid-" + Guid.NewGuid().ToString("N"));
        _dirs.Add(dir);
        return Path.Combine(dir, "app.pid");
    }

    // ---- 测试替身 ----
    private sealed class FakeExecutor : ICommandExecutor
    {
        public int SpawnPid { get; set; } = 4321;
        public bool Alive { get; set; } = true;
        public CommandRequest? LastRun { get; private set; }
        public CommandRequest? LastSpawn { get; private set; }
        public List<int> Killed { get; } = new();

        public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
        {
            LastRun = request;
            return Task.FromResult(new CommandResult { ExitCode = 0, StandardOutput = "done" });
        }

        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct)
        {
            LastSpawn = request;
            return Task.FromResult(SpawnPid);
        }

        public Task KillTreeAsync(int pid, CancellationToken ct)
        {
            Killed.Add(pid);
            Alive = false;
            return Task.CompletedTask;
        }

        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();

        public bool IsProcessAlive(int pid) => Alive;

        public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.CompletedTask;
    }

    private static CustomerModuleExecItemDefinition Item(string command, bool isService = false, string pidPath = "")
        => new()
        {
            Id = "run",
            Name = "Run",
            Command = command,
            IsService = isService,
            PidPath = pidPath,
        };

    // ---- 一次性执行 ----

    [Fact]
    public async Task RunOnce_splits_command_into_file_and_arguments()
    {
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor);

        var result = await runtime.RunOnceAsync(Item("echo hello world"), CancellationToken.None);

        result.StandardOutput.Should().Be("done");
        executor.LastRun.Should().NotBeNull();
        executor.LastRun!.FileName.Should().Be("echo");
        executor.LastRun.Arguments.Should().Equal("hello", "world");
        // 关键约束：不经 shell（UseShellExecute 保持 false，参数逐项传递）。
        executor.LastRun.UseShellExecute.Should().BeFalse();
    }

    [Fact]
    public async Task RunOnce_file_type_uses_script_path_without_arguments()
    {
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor);
        var item = new CustomerModuleExecItemDefinition
        {
            Id = "script",
            CommandType = CustomerCommandType.File,
            CommandFile = "/opt/tools/run.sh",
        };

        await runtime.RunOnceAsync(item, CancellationToken.None);

        executor.LastRun!.FileName.Should().Be("/opt/tools/run.sh");
        executor.LastRun.Arguments.Should().BeEmpty();
    }

    [Fact]
    public async Task RunOnce_empty_command_fails_without_calling_executor()
    {
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor);

        var result = await runtime.RunOnceAsync(Item("   "), CancellationToken.None);

        result.ExitCode.Should().Be(-1);
        result.StandardError.Should().NotBeEmpty();
        executor.LastRun.Should().BeNull();
    }

    [Fact]
    public async Task RunOnce_executes_real_process_and_captures_output()
    {
        // 真实进程冒烟：验证「执行」按钮链路（切分 → ArgumentList → 捕获输出）。
        var runtime = new CustomerModuleRuntime(new CommandExecutionService());
        var command = OperatingSystem.IsWindows()
            ? "cmd /c echo customer-ok"
            : "/bin/sh -c 'echo customer-ok'";

        var result = await runtime.RunOnceAsync(Item(command), CancellationToken.None);

        result.ExitCode.Should().Be(0);
        result.StandardOutput.Should().Contain("customer-ok");
    }

    // ---- 服务启停 ----

    [Fact]
    public async Task StartService_records_pid_writes_pid_file_and_reports_running()
    {
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor);
        var pidPath = NewPidPath();
        var module = new CustomerModuleDefinition { Id = "svc", Label = "svc", IsService = true };
        var item = Item("myapp --serve", isService: true, pidPath: pidPath);

        var result = await runtime.StartServiceAsync(module, item, CancellationToken.None);

        result.Started.Should().BeTrue();
        result.Pid.Should().Be(4321);
        executor.LastSpawn!.FileName.Should().Be("myapp");
        File.Exists(pidPath).Should().BeTrue();
        File.ReadAllText(pidPath).Trim().Should().Be("4321");
        runtime.IsRunning(module, item).Should().BeTrue();
        runtime.CurrentPid(module, item).Should().Be(4321);
    }

    [Fact]
    public async Task StopService_kills_recorded_pid_and_removes_pid_file()
    {
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor);
        var pidPath = NewPidPath();
        var module = new CustomerModuleDefinition { Id = "svc", Label = "svc", IsService = true };
        var item = Item("myapp --serve", isService: true, pidPath: pidPath);
        await runtime.StartServiceAsync(module, item, CancellationToken.None);

        await runtime.StopServiceAsync(module, item, CancellationToken.None);

        executor.Killed.Should().Equal(4321);
        File.Exists(pidPath).Should().BeFalse();
        runtime.IsRunning(module, item).Should().BeFalse();
    }

    [Fact]
    public async Task StopService_without_pid_is_noop()
    {
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor);
        var module = new CustomerModuleDefinition { Id = "svc", Label = "svc", IsService = true };

        var result = await runtime.StopServiceAsync(module, Item("x", isService: true), CancellationToken.None);

        result.Should().BeTrue();
        executor.Killed.Should().BeEmpty();
    }

    [Fact]
    public async Task StartService_only_run_one_stops_other_items()
    {
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor);
        var first = new CustomerModuleExecItemDefinition { Id = "a", Command = "svc-a", IsService = true };
        var second = new CustomerModuleExecItemDefinition { Id = "b", Command = "svc-b", IsService = true };
        var module = new CustomerModuleDefinition
        {
            Id = "svc",
            Label = "svc",
            IsService = true,
            IsOnlyRunOne = true,
            Items = new[] { first, second },
        };

        await runtime.StartServiceAsync(module, first, CancellationToken.None);
        executor.Alive = true;
        await runtime.StartServiceAsync(module, second, CancellationToken.None);

        // 互斥：启动 b 时先杀掉 a 的进程。
        executor.Killed.Should().Contain(4321);
    }

    // ---- 目录与注册 ----

    [Fact]
    public void ToDescriptor_marks_customer_and_maps_metadata()
    {
        var module = new CustomerModuleDefinition { Id = "my-tools", Label = "我的工具", IsService = true };

        var descriptor = module.ToDescriptor();

        descriptor.IsCustomer.Should().BeTrue();
        descriptor.Flag.Name.Should().Be("my-tools");
        descriptor.DisplayName.Should().Be("我的工具");
        descriptor.Category.Should().Be(ModuleCategory.Other);
        // 无 PlatformProfile → 描述符不声明平台生命周期（走 CustomerModuleRuntime）。
        descriptor.IsService.Should().BeFalse();
    }

    [Fact]
    public void Lifecycle_and_queryable_flags_exclude_customer_modules()
    {
        var module = new CustomerModuleDefinition { Id = "my-tools", Label = "我的工具", IsService = true };
        var official = new ModuleDescriptor
        {
            Flag = new ModuleFlag("nginx"),
            Category = ModuleCategory.WebServer,
            ImplementationType = "X",
            IsService = true,
        };
        var catalog = new ModuleCatalog(new[] { official });
        CustomerModuleCatalog.FromModules(new[] { module }).RegisterInto(catalog);

        catalog.LifecycleFlags().Select(f => f.Name).Should().Equal("nginx");
        catalog.QueryableFlags().Select(f => f.Name).Should().Equal("nginx");
    }

    [Fact]
    public void RegisterInto_adds_customer_module_to_registry()
    {
        var catalog = new ModuleCatalog(Array.Empty<ModuleDescriptor>());
        var customer = CustomerModuleCatalog.FromModules(
            new[] { new CustomerModuleDefinition { Id = "my-tools", Label = "我的工具", IsService = true } });

        var skipped = customer.RegisterInto(catalog);

        skipped.Should().BeEmpty();
        catalog.All.Should().ContainSingle();
        var resolved = catalog.Resolve(new ModuleFlag("my-tools"));
        resolved.Should().NotBeNull();
        resolved!.IsCustomer.Should().BeTrue();
        customer.Resolve(new ModuleFlag("my-tools"))!.Label.Should().Be("我的工具");
    }

    [Fact]
    public void RegisterInto_skips_conflict_with_official_module()
    {
        var official = new ModuleDescriptor
        {
            Flag = new ModuleFlag("nginx"),
            Category = ModuleCategory.WebServer,
            ImplementationType = "X",
        };
        var catalog = new ModuleCatalog(new[] { official });
        var customer = CustomerModuleCatalog.FromModules(
            new[] { new CustomerModuleDefinition { Id = "nginx", Label = "假 nginx" } });

        var skipped = customer.RegisterInto(catalog);

        skipped.Should().ContainSingle().Which.Name.Should().Be("nginx");
        // 官方模块未被顶替。
        catalog.Resolve(new ModuleFlag("nginx"))!.IsCustomer.Should().BeFalse();
        catalog.Resolve(new ModuleFlag("nginx"))!.ImplementationType.Should().Be("X");
    }
}
