using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// 语言与运行时类别：Go（node / java 已在各自文件覆盖）。
/// </summary>
/// <remarks>
/// Go 模块是 <c>IsService=false</c> 的工具型——判据落在「能编译并执行」上，
/// 而不是「go.exe 能打印版本」。
/// <para>
/// 两条判据：① <c>go run</c> 输出计算结果 <c>42</c>（排除空壳）；
/// ② 用它起 HTTP 服务并取回正文（排除「能算算术但标准库残缺」）。
/// 第二条对 Go 尤其有意义：<c>net/http</c> 会连带拉起 <c>crypto/tls</c> 等一大串标准库，
/// 只有完整工具链才能编译通过。
/// </para>
/// <para>
/// 为什么不先 <c>go build</c> 再跑产物：<c>go run</c> 本身就走完了「编译 → 链接 → 执行」，
/// 多一步 build 只是多一个可以失败的地方，并不提供新的证据。
/// </para>
/// </remarks>
public sealed class GoFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "golang";

    /// <inheritdoc />
    protected override string SceneName => "lang-go";

    // 工具型模块没有常驻进程。
    /// <inheritdoc />
    protected override bool StartOnInitialize => false;

    /// <summary>安装出来的 go 可执行文件。</summary>
    public string GoExe { get; private set; } = string.Empty;

    /// <inheritdoc />
    protected override Task OnInstalledAsync()
    {
        GoExe = FindExe("go.exe");
        File.Exists(GoExe).Should().BeTrue($"安装后必须存在 go.exe：{GoExe}");
        return Task.CompletedTask;
    }

    // 没有常驻进程可等。
    /// <inheritdoc />
    protected override Task WaitReadyAsync() => Task.CompletedTask;
}

/// <summary>Go 真链路：编译执行 + 承载 HTTP 服务。</summary>
public sealed class GoRuntimeE2eTests : IClassFixture<GoFixture>
{
    private readonly GoFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public GoRuntimeE2eTests(GoFixture fixture) => _fixture = fixture;

    /// <summary>编译并运行一份程序，取回计算结果。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ExecutesProgram_AndPrintsComputedResult()
    {
        var dir = Path.Combine(_fixture.RunPath, "go-hello");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(
            Path.Combine(dir, "main.go"),
            "package main\n\nimport \"fmt\"\n\nfunc main() { fmt.Println(20 + 22) }\n",
            new UTF8Encoding(false)).ConfigureAwait(false);

        var result = await E2eEnvironment.RunProcessAsync(
            _fixture.GoExe, dir, TimeSpan.FromMinutes(5), "run", "main.go").ConfigureAwait(false);

        result.ExitCode.Should().Be(
            0, "go run 必须成功；stderr：" + CliResult.Clip(result.StdErr, 800));
        result.StdOut.Trim().Should().Be(
            "42", "必须输出计算结果；输出 \"20 + 22\" 说明源码被当文本处理而不是编译执行");
    }

    /// <summary>用这个工具链起一个 HTTP 服务并取回正文。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ServesHttp_FromProgramBuiltByInstalledToolchain()
    {
        var port = E2eEnvironment.FreePort();
        var token = "go-e2e-" + Guid.NewGuid().ToString("N")[..8];
        var dir = Path.Combine(_fixture.RunPath, "go-http");
        Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(
            Path.Combine(dir, "main.go"),
            "package main\n\n" +
            "import (\n\t\"net/http\"\n\t\"os\"\n)\n\n" +
            "func main() {\n" +
            "\ttoken := os.Args[2]\n" +
            "\thttp.HandleFunc(\"/\", func(w http.ResponseWriter, r *http.Request) { _, _ = w.Write([]byte(token)) })\n" +
            "\t_ = http.ListenAndServe(\"127.0.0.1:\"+os.Args[1], nil)\n" +
            "}\n",
            new UTF8Encoding(false)).ConfigureAwait(false);

        var psi = new ProcessStartInfo(_fixture.GoExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dir,
        };
        foreach (var arg in new[] { "run", "main.go", port.ToString(CultureInfo.InvariantCulture), token })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi);
        process.Should().NotBeNull("go run 必须能拉起");
        try
        {
            // 首次 go run 要编译 net/http 连带的一批标准库，窗口给宽一点。
            var probe = await E2eEnvironment
                .WaitForHttpAsync(
                    string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/"),
                    string.Empty,
                    TimeSpan.FromMinutes(3))
                .ConfigureAwait(false);

            probe.Status.Should().Be(200, "Go 起的 HTTP 服务必须能应答；正文：" + CliResult.Clip(probe.Body, 400));
            probe.Body.Should().Contain(token, "正文必须来自程序里那个随机串");
        }
        finally
        {
            // 留一个 go 子进程会占着端口；go run 还会派生真正的程序进程，必须整树杀。
            try
            {
                if (!process!.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // 已经退出了。
            }
        }
    }
}
