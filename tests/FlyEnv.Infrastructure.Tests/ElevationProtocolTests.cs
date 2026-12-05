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

    // ---- 安全加固：环境变量注入面 / 载荷上限 ----

    [Theory(DisplayName = "环境变量：动态加载器注入键一律拒绝（大小写不敏感）")]
    [InlineData("LD_PRELOAD")]
    [InlineData("ld_preload")]
    [InlineData("LD_LIBRARY_PATH")]
    [InlineData("LD_AUDIT")]
    [InlineData("DYLD_INSERT_LIBRARIES")]
    public void ValidateEnvironment_DeniesLoaderInjection(string key)
    {
        var env = new Dictionary<string, string> { [key] = "/tmp/evil.so" };
        ElevationProtocol.ValidateEnvironment(env).Should().NotBeNull().And.Contain(key);
    }

    [Theory(DisplayName = "环境变量：模块真正需要的键必须放行（否则每次提权都被误拒）")]
    [InlineData("PHPRC")]
    [InlineData("MYSQL_HOME")]
    [InlineData("PATH")]
    [InlineData("TEMP")]
    public void ValidateEnvironment_AllowsModuleKeys(string key)
    {
        var env = new Dictionary<string, string> { [key] = "x" };
        ElevationProtocol.ValidateEnvironment(env).Should().BeNull();
    }

    [Fact(DisplayName = "环境变量：空/缺省环境视为合法")]
    public void ValidateEnvironment_NullOrEmpty_Allowed()
    {
        ElevationProtocol.ValidateEnvironment(null).Should().BeNull();
        ElevationProtocol.ValidateEnvironment(new Dictionary<string, string>()).Should().BeNull();
    }

    [Fact(DisplayName = "载荷上限：超过 1 MiB 的结果文件拒绝读取（防主进程被 OOM）")]
    public void ReadResult_TooLarge_Throws()
    {
        var path = Path.Combine(_dir, ElevationProtocol.ResultFileName);
        // 写一个超过上限的文件（内容不必是合法 JSON——大小检查在解析之前）。
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            stream.SetLength(ElevationProtocol.MaxPayloadBytes + 1);

        FluentActions.Invoking(() => ElevationProtocol.ReadResult(path))
            .Should().Throw<InvalidOperationException>();
    }

    [Fact(DisplayName = "载荷上限：请求文件同样受限")]
    public void ReadRequest_TooLarge_Throws()
    {
        var path = Path.Combine(_dir, ElevationProtocol.RequestFileName);
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            stream.SetLength(ElevationProtocol.MaxPayloadBytes + 1);

        FluentActions.Invoking(() => ElevationProtocol.ReadRequest(path))
            .Should().Throw<InvalidOperationException>();
    }

    [Fact(DisplayName = "helper：请求注入 LD_PRELOAD → 拒绝执行并回写错误（退出码 6）")]
    public async Task Host_RejectsLoaderInjection()
    {
        var requestPath = Path.Combine(_dir, ElevationProtocol.RequestFileName);
        ElevationProtocol.WriteRequest(requestPath, new ElevationRequest
        {
            Token = "tok",
            Mode = "run",
            FileName = "definitely-not-a-real-command",
            Environment = new Dictionary<string, string> { ["LD_PRELOAD"] = "/tmp/evil.so" },
        });
        File.WriteAllText(Path.Combine(_dir, ElevationProtocol.TokenFileName), "tok");

        var exitCode = await ElevatedCommandHost.RunAsync(_dir, "tok");

        exitCode.Should().Be(6);
        var result = ElevationProtocol.ReadResult(Path.Combine(_dir, ElevationProtocol.ResultFileName));
        result!.ExitCode.Should().Be(-1);
        result.Error.Should().Contain("LD_PRELOAD");
    }
}
