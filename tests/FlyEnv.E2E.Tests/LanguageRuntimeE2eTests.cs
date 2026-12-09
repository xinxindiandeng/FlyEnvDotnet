using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// 语言与运行时类别：Node.js（PHP 已在 <see cref="PhpE2eTests"/> 覆盖）。
/// </summary>
/// <remarks>
/// 为什么选 Node 而不是再挑一个"服务型"运行时：语言模块在注册表里是
/// <c>IsService=false</c> 的工具型——它没有常驻进程，"服务"的含义就是
/// **能按它自己的语义执行代码**。所以判据必须是"执行结果正确"，
/// 而不是"进程起来了"（那对一个工具型模块根本没有意义，裸跑只会打印用法）。
/// <para>
/// 两条判据分别否掉两种假通过：
/// ① <c>node -e "console.log(6*7)"</c> 必须输出 42 —— 排除"只打印版本号就退出"的空壳；
/// ② 用它起一个真的 HTTP 服务并取回正文 —— 排除"能算算术但运行时残缺"（缺标准库/网络栈）。
/// </para>
/// </remarks>
public sealed class NodeFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "node";

    /// <inheritdoc />
    protected override string SceneName => "lang-node";

    // 工具型模块没有常驻进程：起服务这一步对它无意义（裸跑只打印用法并退出）。
    /// <inheritdoc />
    protected override bool StartOnInitialize => false;

    /// <summary>安装出来的 node 可执行文件。</summary>
    public string NodeExe { get; private set; } = string.Empty;

    /// <inheritdoc />
    protected override Task OnInstalledAsync()
    {
        NodeExe = FindExe("node.exe");
        File.Exists(NodeExe).Should().BeTrue($"安装后必须存在 node.exe：{NodeExe}");
        return Task.CompletedTask;
    }

    // 没有常驻进程可等；"就绪"由用例自己用执行结果证明。
    /// <inheritdoc />
    protected override Task WaitReadyAsync() => Task.CompletedTask;
}

/// <summary>Node 真链路：解释器能算、能起 HTTP 服务并返回我们写的内容。</summary>
public sealed class LanguageRuntimeE2eTests : IClassFixture<NodeFixture>
{
    private readonly NodeFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public LanguageRuntimeE2eTests(NodeFixture fixture) => _fixture = fixture;

    /// <summary>执行一段脚本并取回结果：证明解释器真的在跑代码。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ExecutesScript_AndPrintsComputedResult()
    {
        // 6*7 而不是字面 42：只有"被算过"才会得到 42；原样回显时看到的是 "6*7"。
        var result = await E2eEnvironment.RunProcessAsync(
            _fixture.NodeExe, _fixture.RunPath, TimeSpan.FromMinutes(2),
            "-e", "console.log(6*7)").ConfigureAwait(false);

        result.ExitCode.Should().Be(0, "执行脚本必须成功；stderr：" + CliResult.Clip(result.StdErr, 600));
        result.StdOut.Trim().Should().Be(
            "42", "必须输出计算结果；输出 \"6*7\" 说明脚本被当成字符串回显而不是执行");
    }

    /// <summary>用这个运行时起一个 HTTP 服务并取回正文：证明它能承载真实服务。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ServesHttp_FromScriptRunByInstalledRuntime()
    {
        var port = E2eEnvironment.FreePort();
        var token = "node-e2e-" + Guid.NewGuid().ToString("N")[..8];
        var script = Path.Combine(_fixture.RunPath, "e2e-server.js");

        // 端口写进脚本：用固定端口会在 CI 上与别的进程撞，撞了还看不出是"测试写错了"。
        await File.WriteAllTextAsync(
            script,
            "require('http').createServer(function (req, res) { res.writeHead(200, {'Content-Type': 'text/plain'});" +
            " res.end('" + token + "'); }).listen(" + port.ToString(CultureInfo.InvariantCulture) + ", '127.0.0.1');",
            new UTF8Encoding(false)).ConfigureAwait(false);

        var psi = new ProcessStartInfo(_fixture.NodeExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _fixture.RunPath,
        };
        psi.ArgumentList.Add(script);

        using var process = Process.Start(psi);
        process.Should().NotBeNull("node 进程必须能拉起");
        try
        {
            var probe = await E2eEnvironment
                .WaitForHttpAsync($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/", string.Empty,
                    TimeSpan.FromSeconds(60)).ConfigureAwait(false);

            probe.Status.Should().Be(200, "脚本起的 HTTP 服务必须能应答；正文：" + CliResult.Clip(probe.Body, 400));
            probe.Body.Should().Contain(token, "正文必须来自脚本里那个随机串");
        }
        finally
        {
            // 一定要收尾：留一个 node 进程会占着端口，后续场景会在"地址已在使用"上红。
            try
            {
                if (!process!.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // 已经退出了：无事可做。
            }
        }
    }
}
