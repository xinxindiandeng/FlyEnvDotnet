using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Ui.ViewModels;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 自定义模块页 VM：执行项装配、配置/日志读取、一次性执行输出回显。
/// 覆盖 customer-modules.json 声明模块在 UI 侧的真实数据链路（不含 XAML）。
/// </summary>
public sealed class CustomerModuleViewModelTests : IDisposable
{
    // 本用例建的临时目录：进 IDisposable 统一删（以前只建不删，%TEMP% 里攒了 70+ 个 flyenv-custvm-*）。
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

    // 建一个本用例独占的临时目录（登记后由 Dispose 删除）。
    private string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "flyenv-custvm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    // ---- 测试替身 ----
    private sealed class FakeExecutor : ICommandExecutor
    {
        public CommandRequest? LastRun { get; private set; }

        public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
        {
            LastRun = request;
            return Task.FromResult(new CommandResult { ExitCode = 0, StandardOutput = "hello-output" });
        }

        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct) => Task.FromResult(999);

        public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;

        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();

        public bool IsProcessAlive(int pid) => false;

        public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.CompletedTask;
    }

    private static CustomerModuleDefinition Module(string configPath, string logPath) => new()
    {
        Id = "my-tools",
        Label = "我的工具",
        ConfigPaths = new[] { new CustomerPathEntry { Name = "主配置", Path = configPath } },
        LogPaths = new[] { new CustomerPathEntry { Path = logPath } },
        Items = new[]
        {
            new CustomerModuleExecItemDefinition
            {
                Id = "hello",
                Name = "打招呼",
                Comment = "一次性命令",
                Command = "echo hi",
            },
            new CustomerModuleExecItemDefinition
            {
                Id = "serve",
                Name = "服务",
                Command = "myapp --serve",
                IsService = true,
            },
        },
    };

    [Fact]
    public void Constructor_wires_items_and_path_options()
    {
        var vm = new CustomerModuleViewModel(Module("/tmp/a.conf", "/tmp/a.log"), null);

        vm.Title.Should().Be("我的工具");
        vm.Subtitle.Should().Be("my-tools");
        vm.Items.Should().HaveCount(2);
        vm.HasItems.Should().BeTrue();
        vm.HasConfig.Should().BeTrue();
        vm.HasLogs.Should().BeTrue();
        // 有 Name 时下拉显示 Name；无 Name 时回退路径全名。
        vm.ConfigPaths[0].Display.Should().Be("主配置");
        vm.LogPaths[0].Display.Should().Be("/tmp/a.log");
        // 服务项初始状态 = 已停止；一次性项不显示状态。
        vm.Items[1].Status.Should().Be(UiStrings.CustomerStopped);
        vm.Items[0].Status.Should().BeEmpty();
        vm.Items[0].CanRun.Should().BeFalse(); // runtime 为 null → 只读
    }

    [Fact]
    public async Task LoadConfigCommand_reads_selected_file()
    {
        var dir = NewDir();
        var conf = Path.Combine(dir, "app.conf");
        await File.WriteAllTextAsync(conf, "listen 8080;");
        var vm = new CustomerModuleViewModel(Module(conf, Path.Combine(dir, "app.log")), null);

        await vm.LoadConfigCommand.ExecuteAsync(null);

        vm.ConfigText.Should().Be("listen 8080;");
    }

    [Fact]
    public async Task LoadLogCommand_reports_missing_file_instead_of_throwing()
    {
        var dir = NewDir();
        var vm = new CustomerModuleViewModel(Module(Path.Combine(dir, "a.conf"), Path.Combine(dir, "missing.log")), null);

        await vm.LoadLogCommand.ExecuteAsync(null);

        vm.LogText.Should().Contain("missing.log");
        vm.Status.Should().NotBeEmpty();
    }

    [Fact]
    public async Task RunCommand_writes_output_with_exit_code()
    {
        var executor = new FakeExecutor();
        var module = Module("/tmp/a.conf", "/tmp/a.log");
        var vm = new CustomerModuleViewModel(module, new CustomerModuleRuntime(executor));

        vm.Items[0].CanRun.Should().BeTrue();
        await vm.Items[0].RunCommand.ExecuteAsync(null);

        executor.LastRun!.FileName.Should().Be("echo");
        executor.LastRun.Arguments.Should().Equal("hi");
        vm.ExecOutput.Should().Contain("hello-output");
        vm.ExecOutput.Should().Contain("[exit 0]");
    }
}
