using System.Collections.Generic;
using FluentAssertions;
using FlyEnv.Application.CustomerModules;
using FlyEnv.Application.Execution;
using FlyEnv.Application.Logging;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 自定义模块的 isSudo 分支：
/// 未勾选/已提权 → 不碰提权通道；未提权 → 走提权通道；平台不支持 → 明确错误不静默降级。
/// </summary>
/// <remarks>
/// 用**注入式反证**：断言"提权服务没被调用"比断言"结果看起来对"更强——
/// 若实现退化成"无论状态都走提权"，结果仍可能是成功，但用户会被多弹一次 UAC。
/// </remarks>
public class CustomerModuleElevationTests
{
    private sealed class FakeElevation : IElevationService
    {
        public ElevationStatus Status { get; init; } = ElevationStatus.NotElevated;
        public int RunCount { get; private set; }
        public int SpawnCount { get; private set; }
        public int RestartCount { get; private set; }
        public CommandResult RunResult { get; init; } = new() { ExitCode = 0, StandardOutput = "elevated-ok" };
        public int SpawnPid { get; init; } = 7777;

        public Task<ElevatedRunResult> RunElevatedAsync(CommandRequest request, CancellationToken ct)
        {
            RunCount++;
            return Task.FromResult(new ElevatedRunResult { Outcome = RunResult });
        }

        public Task<ElevatedRunResult> SpawnElevatedAsync(CommandRequest request, CancellationToken ct)
        {
            SpawnCount++;
            return Task.FromResult(new ElevatedRunResult { Pid = SpawnPid, Outcome = new CommandResult { ExitCode = 0 } });
        }

        public bool TryRestartElevated()
        {
            RestartCount++;
            return true;
        }
    }

    private sealed class FakeExecutor : ICommandExecutor
    {
        public int RunCount { get; private set; }
        public int SpawnCount { get; private set; }

        public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
        {
            RunCount++;
            return Task.FromResult(new CommandResult { ExitCode = 0, StandardOutput = "plain-ok" });
        }

        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct)
        {
            SpawnCount++;
            return Task.FromResult(5555);
        }

        public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;

        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => Array.Empty<ProcessInfo>();

        public bool IsProcessAlive(int pid) => true;

        public Task WaitForExitAsync(int pid, CancellationToken ct) => Task.CompletedTask;
    }

    private static CustomerModuleDefinition Module(bool isSudo, bool isService = false)
    {
        var item = new CustomerModuleExecItemDefinition
        {
            Id = "item",
            Name = "Item",
            Command = "echo hi",
            IsSudo = isSudo,
            IsService = isService,
        };
        return new CustomerModuleDefinition
        {
            Id = "demo",
            Label = "Demo",
            Items = new[] { item },
        };
    }

    [Fact]
    public async Task Non_sudo_item_never_touches_elevation()
    {
        var elevation = new FakeElevation();
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor, elevation);
        var module = Module(isSudo: false);

        var result = await runtime.RunOnceAsync(module.Items[0], CancellationToken.None);

        result.StandardOutput.Should().Be("plain-ok");
        executor.RunCount.Should().Be(1);
        elevation.RunCount.Should().Be(0, "未勾选 isSudo 却走提权通道 = 每次都白弹 UAC");
    }

    [Fact]
    public async Task Already_elevated_does_not_prompt_again()
    {
        var elevation = new FakeElevation { Status = ElevationStatus.Elevated };
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor, elevation);
        var module = Module(isSudo: true);

        var result = await runtime.RunOnceAsync(module.Items[0], CancellationToken.None);

        result.StandardOutput.Should().Be("plain-ok");
        elevation.RunCount.Should().Be(0, "已是管理员还去 runas 会白弹一次 UAC");
        executor.RunCount.Should().Be(1);
    }

    [Fact]
    public async Task Not_elevated_routes_through_elevation()
    {
        var elevation = new FakeElevation();
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor, elevation);
        var module = Module(isSudo: true);

        var result = await runtime.RunOnceAsync(module.Items[0], CancellationToken.None);

        result.StandardOutput.Should().Be("elevated-ok");
        elevation.RunCount.Should().Be(1);
        executor.RunCount.Should().Be(0, "未提权时不能先以普通权限执行一遍");
    }

    [Fact]
    public async Task Unsupported_platform_reports_readable_error()
    {
        var elevation = new FakeElevation { Status = ElevationStatus.Unsupported };
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor, elevation);
        var module = Module(isSudo: true);

        var result = await runtime.RunOnceAsync(module.Items[0], CancellationToken.None);

        result.ExitCode.Should().Be(-1);
        result.StandardError.Should().Contain("不支持");
        executor.RunCount.Should().Be(0, "不支持提权时绝不能用普通权限假装执行");
        elevation.RunCount.Should().Be(0);
    }

    [Fact]
    public async Task Sudo_service_start_returns_elevated_pid()
    {
        var elevation = new FakeElevation();
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor, elevation);
        var module = Module(isSudo: true, isService: true);

        var started = await runtime.StartServiceAsync(module, module.Items[0], CancellationToken.None);

        started.Pid.Should().Be(7777);
        started.Started.Should().BeTrue();
        elevation.SpawnCount.Should().Be(1);
        executor.SpawnCount.Should().Be(0);
    }

    [Fact]
    public async Task Sudo_service_on_unsupported_platform_fails_without_spawning()
    {
        var elevation = new FakeElevation { Status = ElevationStatus.Unsupported };
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor, elevation);
        var module = Module(isSudo: true, isService: true);

        var started = await runtime.StartServiceAsync(module, module.Items[0], CancellationToken.None);

        started.Started.Should().BeFalse();
        started.Error.Should().Contain("不支持");
        executor.SpawnCount.Should().Be(0);
    }

    [Fact]
    public async Task Missing_elevation_service_treats_sudo_as_unsupported()
    {
        // 组合根漏注入时的行为必须"明确失败"，不能悄悄以普通权限执行。
        var executor = new FakeExecutor();
        var runtime = new CustomerModuleRuntime(executor);
        var module = Module(isSudo: true);

        var result = await runtime.RunOnceAsync(module.Items[0], CancellationToken.None);

        result.ExitCode.Should().Be(-1);
        executor.RunCount.Should().Be(0);
        runtime.ElevationStatus.Should().Be(ElevationStatus.Unsupported);
    }

    // 审计是 A9 六类"必须留痕"之一：提权执行必须写一条 Privilege 事件；
    // 普通执行不该写（否则审计被高频噪声淹没）。
    private sealed class RecordingAudit : IAuditSink
    {
        public List<AuditEvent> Events { get; } = new();

        public Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Elevated_run_writes_privilege_audit()
    {
        var audit = new RecordingAudit();
        var runtime = new CustomerModuleRuntime(new FakeExecutor(), new FakeElevation(), audit);
        var module = Module(isSudo: true);

        await runtime.RunOnceAsync(module.Items[0], CancellationToken.None);

        audit.Events.Should().ContainSingle();
        var entry = audit.Events[0];
        entry.Category.Should().Be(AuditCategory.Privilege);
        entry.Action.Should().Be("RunElevated");
        entry.Module.Should().Be("item");
        entry.Detail.Should().Contain("exit=0").And.Contain("canceled=False");
    }

    [Fact]
    public async Task Plain_run_writes_no_audit()
    {
        var audit = new RecordingAudit();
        var runtime = new CustomerModuleRuntime(new FakeExecutor(), new FakeElevation(), audit);
        var module = Module(isSudo: false);

        await runtime.RunOnceAsync(module.Items[0], CancellationToken.None);

        audit.Events.Should().BeEmpty("只有走了提权通道才留痕");
    }

    [Fact]
    public async Task Audit_failure_does_not_fail_the_command()
    {
        // 审计写盘失败（磁盘满/权限）不能让用户的服务起不来。
        var runtime = new CustomerModuleRuntime(new FakeExecutor(), new FakeElevation(), new ThrowingAudit());
        var module = Module(isSudo: true);

        var result = await runtime.RunOnceAsync(module.Items[0], CancellationToken.None);

        result.StandardOutput.Should().Be("elevated-ok");
    }

    private sealed class ThrowingAudit : IAuditSink
    {
        public Task RecordAsync(AuditEvent auditEvent, CancellationToken ct)
            => throw new IOException("audit disk full");
    }
}
