using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using FlyEnv.Infrastructure.Execution;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// CommandExecutionService 存活判定/退出等待契约测试（FUNC-01 真实启停配套）。
/// IsProcessAlive：真进程 true / 不存在 pid false / 非正 pid false。
/// WaitForExitAsync：非正 pid 立即返回（无进程可等待）。
/// </summary>
public class CommandExecutionServiceLivenessTests
{
    private readonly CommandExecutionService _service = new();

    [Fact(DisplayName = "IsProcessAlive：当前进程 → true")]
    public void IsProcessAlive_RunningProcess_ReturnsTrue()
    {
        _service.IsProcessAlive(Environment.ProcessId).Should().BeTrue();
    }

    [Fact(DisplayName = "IsProcessAlive：不存在的 pid → false")]
    public void IsProcessAlive_MissingProcess_ReturnsFalse()
    {
        // 一个几乎不可能被占用的高位 pid（进程表通常远小于此）；即便被占用也只是测试语义漂移。
        _service.IsProcessAlive(int.MaxValue - 1).Should().BeFalse();
    }

    [Theory(DisplayName = "IsProcessAlive：非正 pid → false")]
    [InlineData(0)]
    [InlineData(-1)]
    public void IsProcessAlive_NonPositivePid_ReturnsFalse(int pid)
    {
        _service.IsProcessAlive(pid).Should().BeFalse();
    }

    [Theory(DisplayName = "WaitForExitAsync：非正 pid 立即返回（不抛错、不挂起）")]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task WaitForExitAsync_NonPositivePid_CompletesImmediately(int pid)
    {
        var timeout = Task.Delay(2000);
        var done = await Task.WhenAny(_service.WaitForExitAsync(pid, CancellationToken.None), timeout);
        done.Should().NotBe(timeout, "实现不应挂起（应即时返回）");
        await done; // 确保无异常上抛
    }
}
