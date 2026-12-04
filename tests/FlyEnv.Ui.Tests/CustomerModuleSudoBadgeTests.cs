using FluentAssertions;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Execution;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Ui.ViewModels;
using Xunit;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 提权相关的界面投影：执行项「管理员」徽标三态、以及「以管理员身份重启」入口的可见性。
/// </summary>
/// <remarks>
/// 这三个状态在修复前完全不存在（运行页无任何 IsSudo 标记），
/// 因此断言的重点是"**区分**"：已提权 / 执行时确认 / 平台不支持，三句话不能合并成一句。
/// </remarks>
public class CustomerModuleSudoBadgeTests
{
    private sealed class FakeElevation : IElevationService
    {
        public ElevationStatus Status { get; init; } = ElevationStatus.NotElevated;
        public int RestartCount { get; private set; }

        public Task<ElevatedRunResult> RunElevatedAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new ElevatedRunResult());

        public Task<ElevatedRunResult> SpawnElevatedAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new ElevatedRunResult());

        public bool TryRestartElevated()
        {
            RestartCount++;
            return true;
        }
    }

    private sealed class NoopExecutor : ICommandExecutor
    {
        public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new CommandResult());

        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct) => Task.FromResult(1);

        public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;

        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();

        public bool IsProcessAlive(int pid) => true;

        public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.CompletedTask;
    }

    private static CustomerModuleDefinition Module(bool isSudo)
        => new()
        {
            Id = "demo",
            Label = "Demo",
            Items = new[]
            {
                new CustomerModuleExecItemDefinition { Id = "i", Name = "I", Command = "echo hi", IsSudo = isSudo },
            },
        };

    [Fact]
    public void Sudo_badge_is_hidden_for_plain_items()
    {
        var vm = new CustomerModuleViewModel(Module(isSudo: false), runtime: null);

        vm.Items[0].IsSudo.Should().BeFalse();
        vm.Items[0].SudoText.Should().BeEmpty();
    }

    [Fact]
    public void Sudo_badge_distinguishes_not_elevated()
    {
        var runtime = new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation());
        var vm = new CustomerModuleViewModel(Module(isSudo: true), runtime);

        vm.Items[0].IsSudo.Should().BeTrue();
        vm.Items[0].SudoText.Should().Contain("执行时确认");
    }

    [Fact]
    public void Sudo_badge_distinguishes_already_elevated()
    {
        var runtime = new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation { Status = ElevationStatus.Elevated });
        var vm = new CustomerModuleViewModel(Module(isSudo: true), runtime);

        vm.Items[0].SudoText.Should().NotContain("执行时确认");
        vm.Items[0].SudoText.Should().NotContain("不支持");
    }

    [Fact]
    public void Sudo_badge_distinguishes_unsupported_platform()
    {
        var runtime = new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation { Status = ElevationStatus.Unsupported });
        var vm = new CustomerModuleViewModel(Module(isSudo: true), runtime);

        vm.Items[0].SudoText.Should().Contain("不支持");
    }

    [Fact]
    public void Restart_entry_is_visible_only_when_it_can_help()
    {
        // 未提权 + 有 isSudo 项 → 显示（这正是"UAC 被禁用/标准用户"的出路）。
        var notElevated = new CustomerModuleViewModel(
            Module(isSudo: true),
            new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation()));
        notElevated.CanRestartElevated.Should().BeTrue();

        // 已是管理员 → 重启无意义。
        var elevated = new CustomerModuleViewModel(
            Module(isSudo: true),
            new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation { Status = ElevationStatus.Elevated }));
        elevated.CanRestartElevated.Should().BeFalse();

        // 没有 isSudo 项 → 与提权无关。
        var plain = new CustomerModuleViewModel(
            Module(isSudo: false),
            new CustomerModuleRuntime(new NoopExecutor(), new FakeElevation()));
        plain.CanRestartElevated.Should().BeFalse();
    }

    [Fact]
    public void Restart_command_calls_elevation_and_then_exits()
    {
        var elevation = new FakeElevation();
        var exited = false;
        var vm = new CustomerModuleViewModel(
            Module(isSudo: true),
            new CustomerModuleRuntime(new NoopExecutor(), elevation),
            exitAfterRestart: () => exited = true);

        vm.RestartElevatedCommand.Execute(null);

        elevation.RestartCount.Should().Be(1);
        // 只拉起不退出会造成"两个实例并存"，退出时机由组合根决定（这里用回调验证契约）。
        exited.Should().BeTrue();
    }
}
