using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Privileges;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 端口特权门禁（Linux rootless）：启动**之前**判定能否绑定档案声明的特权端口。
///
/// <para>为什么这条门禁值得单独测：不拦的话，普通用户在 Linux 上启动 nginx 的表现是
/// "进程起来又立刻没了"，日志里只有一行 <c>bind() failed (13: Permission denied)</c>。
/// 这与"配置写错""依赖缺失"几乎无法区分，用户会去翻 nginx.conf——而真正要做的只是
/// 一条 <c>setcap</c>。门禁的价值全在"提前 + 给出可执行的一步"，所以断言必须落在：</para>
/// <list type="bullet">
/// <item>判定为缺少能力时，**进程一次都不许被拉起**（<c>SpawnCount == 0</c>）；</item>
/// <item>错误码稳定为 <c>app.service.privilegedPortNeedsGrant</c>（UI/CLI 据此分支）；</item>
/// <item>错误消息里带上真实端口与可粘贴命令（否则等于只说"不行"）；</item>
/// <item>判定为已满足/无需特权时，启动路径完全不受影响（不许误拦）。</item>
/// </list>
/// </summary>
public partial class LifecycleCoordinatorTests
{
    // 可编程探针：只决定判定结果，不做任何系统调用（真实实现在 LinuxPortPrivilegeProbe）。
    private sealed class StubPrivilegeProbe : IPortPrivilegeProbe
    {
        private readonly PortPrivilegeDecision _decision;
        public int EvaluateCount { get; private set; }
        public IReadOnlyList<int>? LastPorts { get; private set; }
        public string? LastBinary { get; private set; }

        public StubPrivilegeProbe(PortPrivilegeDecision decision) => _decision = decision;

        public PortPrivilegeDecision Evaluate(IReadOnlyList<int>? declaredPorts, string? binaryPath)
        {
            EvaluateCount++;
            LastPorts = declaredPorts;
            LastBinary = binaryPath;
            return _decision with { BinaryPath = binaryPath };
        }

        public Task<PrivilegeActionResult> GrantAsync(string binaryPath, CancellationToken ct)
            => Task.FromResult(PrivilegeActionResult.Ok("stub grant"));

        public Task<PrivilegeActionResult> RevokeAsync(string binaryPath, CancellationToken ct)
            => Task.FromResult(PrivilegeActionResult.Ok("stub revoke"));
    }

    private static PortPrivilegeDecision NeedsGrant() => new()
    {
        State = PortPrivilegeState.NeedsGrant,
        Reason = PortPrivilegeReason.MissingCapability,
        PrivilegedPorts = [80, 443],
        UnprivilegedPortStart = 1024,
        SuggestedCommand = "sudo setcap cap_net_bind_service=+ep '/tmp/nginx'",
        Detail = "端口 80, 443 低于特权分界线 1024，当前身份无 CAP_NET_BIND_SERVICE",
    };

    [Fact(DisplayName = "端口特权不足 → 启动被拦下，且进程一次都没被拉起")]
    public async Task Start_PrivilegeMissing_BlocksBeforeSpawn()
    {
        var probe = new StubPrivilegeProbe(NeedsGrant());
        var fx = await TestFixture.BuildAsync(portPrivileges: probe);
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.privilegedPortNeedsGrant");
            // 关键断言：拦在 SpawnTree 之前。若这里变成 1，说明门禁被放到了启动之后——
            // 那样用户仍会看到"服务启动失败"，只是多了条日志，等于没解决问题。
            fx.Executor.SpawnCount.Should().Be(0);
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();

            // 消息必须给出真实端口与可执行命令（只说"权限不足"等于没说）。
            result.Error.Message.Should().Contain("80, 443");
            result.Error.Message.Should().Contain("setcap cap_net_bind_service=+ep");

            // 判定用的是档案声明的端口，不是硬编码的 80。
            probe.LastPorts.Should().BeEquivalentTo(new[] { 80, 443 });
            probe.LastBinary.Should().NotBeNullOrWhiteSpace();
        }
        finally { await fx.DisposeAsync(); }
    }

    [Fact(DisplayName = "端口特权已满足 → 启动照常（不许误拦）")]
    public async Task Start_PrivilegeSatisfied_StartsNormally()
    {
        var probe = new StubPrivilegeProbe(new PortPrivilegeDecision
        {
            State = PortPrivilegeState.AlreadyPermitted,
            Reason = PortPrivilegeReason.FileCapabilityPresent,
            PrivilegedPorts = [80, 443],
            UnprivilegedPortStart = 1024,
            Detail = "已带 cap_net_bind_service",
        });
        var fx = await TestFixture.BuildAsync(portPrivileges: probe);
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            probe.EvaluateCount.Should().Be(1);
            fx.Executor.SpawnCount.Should().Be(1);
        }
        finally { await fx.DisposeAsync(); }
    }

    [Fact(DisplayName = "无特权端口（NotRequired）→ 启动照常")]
    public async Task Start_NoPrivilegedPort_StartsNormally()
    {
        var probe = new StubPrivilegeProbe(new PortPrivilegeDecision
        {
            State = PortPrivilegeState.NotRequired,
            Reason = PortPrivilegeReason.NoPrivilegedPort,
            UnprivilegedPortStart = 1024,
            Detail = "声明端口均不低于 1024",
        });
        var fx = await TestFixture.BuildAsync(portPrivileges: probe);
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
        }
        finally { await fx.DisposeAsync(); }
    }

    [Fact(DisplayName = "未接入探针（null）→ 不做判定，行为与接入前一致")]
    public async Task Start_NoProbe_DoesNotEvaluate()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            fx.Executor.SpawnCount.Should().Be(1);
        }
        finally { await fx.DisposeAsync(); }
    }
}
