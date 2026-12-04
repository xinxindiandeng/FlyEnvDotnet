using System.Text.Json;
using FluentAssertions;
using FlyEnv.Infrastructure.Elevation;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 提权通道协议与 helper 侧执行：
/// 请求/结果往返、schema 拒绝、令牌三方比对、真实子进程输出与退出码、半截文件不误读。
/// </summary>
/// <remarks>
/// 这些用例**不提权**（CI 无法点 UAC），但走的是与线上完全相同的 helper 代码路径
/// （<see cref="ElevatedCommandHost.RunAsync"/>）——提权与否只影响"谁启动它"，
/// 不影响"它怎么执行、怎么回传"。真实 UAC 交互属人工验证项，见方案文档。
/// </remarks>
public class ElevationProtocolTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flyenv-elev-" + Guid.NewGuid().ToString("N"));

    public ElevationProtocolTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言。
        }
    }

    [Fact]
    public void Request_round_trips_all_fields()
    {
        var path = Path.Combine(_dir, ElevationProtocol.RequestFileName);
        var request = new ElevationRequest
        {
            Token = "abc",
            Mode = "run",
            FileName = "cmd.exe",
            Arguments = new[] { "/c", "echo hi" },
            WorkingDirectory = _dir,
            Environment = new Dictionary<string, string> { ["A"] = "1" },
        };

        ElevationProtocol.WriteRequest(path, request);
        var loaded = ElevationProtocol.ReadRequest(path);

        loaded.Should().NotBeNull();
        loaded!.FileName.Should().Be("cmd.exe");
        loaded.Arguments.Should().Equal("/c", "echo hi");
        loaded.WorkingDirectory.Should().Be(_dir);
        loaded.Environment["A"].Should().Be("1");
        loaded.Schema.Should().Be(ElevationProtocol.SchemaVersion);
    }

    [Fact]
    public void Schema_mismatch_is_rejected_not_defaulted()
    {
        var path = Path.Combine(_dir, ElevationProtocol.RequestFileName);
        File.WriteAllText(path, """{"schema":99,"fileName":"cmd.exe"}""");

        var act = () => ElevationProtocol.ReadRequest(path);

        // 关键：不认版本必须抛，而不是按缺省字段执行（错误的默认值比失败更危险）。
        act.Should().Throw<InvalidOperationException>().WithMessage("*99*");
    }

    [Fact]
    public async Task Token_mismatch_refuses_to_execute()
    {
        var path = Path.Combine(_dir, ElevationProtocol.RequestFileName);
        WriteRequest(path, requestToken: "good-token", fileToken: "other-token", command: "echo hi");

        var exitCode = await ElevatedCommandHost.RunAsync(_dir, "good-token");

        exitCode.Should().Be(3);
        var result = ElevationProtocol.ReadResult(Path.Combine(_dir, ElevationProtocol.ResultFileName));
        result!.Error.Should().Contain("令牌");
        // 拒绝时绝不能真的执行命令（ExitCode 保持 -1）。
        result.ExitCode.Should().Be(-1);
    }

    [Fact]
    public async Task Runs_command_and_reports_stdout_and_exit_code()
    {
        if (!OperatingSystem.IsWindows())
            return; // 用例用 cmd.exe 构造确定输出；其他平台由 CI 的 Windows 作业覆盖。

        var path = Path.Combine(_dir, ElevationProtocol.RequestFileName);
        WriteRequest(path, "tok", "tok", "/c", "echo", "hello-elevated");

        var exitCode = await ElevatedCommandHost.RunAsync(_dir, "tok");

        exitCode.Should().Be(0);
        var result = ElevationProtocol.ReadResult(Path.Combine(_dir, ElevationProtocol.ResultFileName));
        result!.StandardOutput.Should().Contain("hello-elevated");
        result.ExitCode.Should().Be(0);
        result.Error.Should().BeEmpty();
    }

    [Fact]
    public async Task Propagates_non_zero_exit_code()
    {
        if (!OperatingSystem.IsWindows())
            return;

        WriteRequest(Path.Combine(_dir, ElevationProtocol.RequestFileName), "tok", "tok", "/c", "exit", "3");

        var exitCode = await ElevatedCommandHost.RunAsync(_dir, "tok");

        exitCode.Should().Be(0); // helper 本身正常完成
        var result = ElevationProtocol.ReadResult(Path.Combine(_dir, ElevationProtocol.ResultFileName));
        result!.ExitCode.Should().Be(3); // 目标命令的退出码被如实回传
    }

    [Fact]
    public void Half_written_result_is_not_read_as_complete()
    {
        // 协议先写 .tmp 再 rename：只有 .tmp 时读方必须看到 null（而不是解析失败的异常）。
        File.WriteAllText(Path.Combine(_dir, ElevationProtocol.ResultFileName + ".tmp"), """{"schema":1,"exitCode":0}""");

        var result = ElevationProtocol.ReadResult(Path.Combine(_dir, ElevationProtocol.ResultFileName));

        result.Should().BeNull();
    }

    private static void WriteRequest(string path, string requestToken, string fileToken, params string[] command)
    {
        var request = new ElevationRequest
        {
            Token = requestToken,
            Mode = "run",
            FileName = "cmd.exe",
            Arguments = command,
        };
        ElevationProtocol.WriteRequest(path, request);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, ElevationProtocol.TokenFileName), fileToken);
    }
}
