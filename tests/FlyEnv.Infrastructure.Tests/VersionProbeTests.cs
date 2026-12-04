using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// VersionProbe 契约测试：stdout/stderr 合并匹配（覆盖 nginx -v 走 stderr 变体）、
/// 未命中返回 null、退出码非零仍探测（部分工具打印版本后非零退出）。
/// </summary>
public class VersionProbeTests
{
    [Fact(DisplayName = "版本在 stderr：合并输出后命中")]
    public async Task Probe_VersionOnStderr_Matches()
    {
        var executor = new StubCommandExecutor
        {
            Result = new CommandResult { ExitCode = 0, StandardError = "nginx version: nginx/1.26.2" },
        };
        var probe = new VersionProbe(executor);

        var version = await probe.ProbeAsync("nginx", ["-v"], "nginx/(\\d+\\.\\d+\\.\\d+)", CancellationToken.None);

        version.Should().Be("1.26.2");
    }

    [Fact(DisplayName = "版本在 stdout：合并输出后命中")]
    public async Task Probe_VersionOnStdout_Matches()
    {
        var executor = new StubCommandExecutor
        {
            Result = new CommandResult { ExitCode = 0, StandardOutput = "node v22.22.2" },
        };
        var probe = new VersionProbe(executor);

        var version = await probe.ProbeAsync("node", ["-v"], "v(\\d+\\.\\d+\\.\\d+)", CancellationToken.None);

        version.Should().Be("22.22.2");
    }

    [Fact(DisplayName = "未命中：返回 null 不抛")]
    public async Task Probe_NoMatch_ReturnsNull()
    {
        var executor = new StubCommandExecutor
        {
            Result = new CommandResult { ExitCode = 0, StandardOutput = "unrelated output" },
        };
        var probe = new VersionProbe(executor);

        var version = await probe.ProbeAsync("foo", [], "ver-(\\d+)", CancellationToken.None);

        version.Should().BeNull();
    }

    [Fact(DisplayName = "退出码非零仍探测（部分工具打印版本后非零退出）")]
    public async Task Probe_NonZeroExit_StillMatches()
    {
        var executor = new StubCommandExecutor
        {
            Result = new CommandResult { ExitCode = 1, StandardError = "PHP 8.3.5 (cli) (built: Jul 1 2026)" },
        };
        var probe = new VersionProbe(executor);

        var version = await probe.ProbeAsync("php", ["-v"], "PHP\\s+(\\d+\\.\\d+\\.\\d+)", CancellationToken.None);

        version.Should().Be("8.3.5");
    }
}
