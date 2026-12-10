using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// 语言与运行时类别：Java（node 已在 <see cref="LanguageRuntimeE2eTests"/> 覆盖）。
/// </summary>
/// <remarks>
/// Java 模块在注册表里是 <c>IsService=false</c> 的工具型——没有常驻进程，
/// 「服务正常」的含义就是**能编译/解释并执行代码**。所以判据不能是「java.exe 能打印版本号」
/// （那连 JRE 都能做到），必须是执行结果正确。
/// <para>
/// 两条判据分别否掉两种假通过：
/// ① <c>java Main.java</c> 输出 <c>42</c> —— 排除「只打印版本就退出」的空壳，
///    同时证明包里有**编译器模块**（单文件源码启动要 jdk.compiler；JRE 跑不了这一步）；
/// ② 用它起一个真的 HTTP 服务并取回正文 —— 排除「能算算术但运行时残缺」。
/// </para>
/// <para>
/// 为什么用单文件源码启动（<c>java Main.java</c>）而不是 javac + java 两步：
/// 它一次覆盖「编译 + 运行」两件事，又不必先落一份 class 文件到磁盘上，
/// 失败时不会与「class 文件写不进去」混在一起。
/// </para>
/// </remarks>
public sealed class JavaFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "java";

    /// <inheritdoc />
    protected override string SceneName => "lang-java";

    // 工具型模块没有常驻进程：起服务这一步对它无意义（裸跑只打印用法并退出）。
    /// <inheritdoc />
    protected override bool StartOnInitialize => false;

    /// <summary>安装出来的 java 可执行文件。</summary>
    public string JavaExe { get; private set; } = string.Empty;

    /// <inheritdoc />
    protected override Task OnInstalledAsync()
    {
        JavaExe = FindExe("java.exe");
        File.Exists(JavaExe).Should().BeTrue($"安装后必须存在 java.exe：{JavaExe}");
        return Task.CompletedTask;
    }

    // 没有常驻进程可等；"就绪"由用例自己用执行结果证明。
    /// <inheritdoc />
    protected override Task WaitReadyAsync() => Task.CompletedTask;
}

/// <summary>Java 真链路：源码能编译执行、能承载 HTTP 服务。</summary>
public sealed class JavaRuntimeE2eTests : IClassFixture<JavaFixture>
{
    private readonly JavaFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public JavaRuntimeE2eTests(JavaFixture fixture) => _fixture = fixture;

    /// <summary>执行一份单文件源码并取回计算结果：证明编译 + 运行都真的发生了。</summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 用 <c>20 + 22</c> 而不是字面 <c>42</c>：只有「被编译并执行过」才会得到 42；
    /// 原样回显时看到的是 <c>20 + 22</c>。若包内只有 JRE，这一步会直接报
    /// 「error: can't find the source file's compiler module」——正是要区分的那种缺陷。
    /// </remarks>
    [E2eFact]
    public async Task ExecutesSingleFileSource_AndPrintsComputedResult()
    {
        var dir = Path.Combine(_fixture.RunPath, "java-src");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(
            Path.Combine(dir, "Main.java"),
            "public class Main { public static void main(String[] args) { System.out.println(20 + 22); } }",
            new UTF8Encoding(false)).ConfigureAwait(false);

        var result = await E2eEnvironment.RunProcessAsync(
            _fixture.JavaExe, dir, TimeSpan.FromMinutes(3), "Main.java").ConfigureAwait(false);

        result.ExitCode.Should().Be(
            0, "编译并执行源码必须成功；stderr：" + CliResult.Clip(result.StdErr, 600));
        result.StdOut.Trim().Should().Be(
            "42", "必须输出计算结果；输出 \"20 + 22\" 说明源码被当文本回显而不是执行");
    }

    /// <summary>用这个 JDK 起一个 HTTP 服务并取回正文：证明它能承载真实服务。</summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 显式带 <c>--add-modules jdk.httpserver</c>：<c>com.sun.net.httpserver</c> 不在
    /// 默认根模块集合里，不指定时在单文件源码模式下会报找不到包——那不是产品缺陷，
    /// 而是 JDK 的模块解析规则，测试自己该把它说清楚。
    /// </remarks>
    [E2eFact]
    public async Task ServesHttp_FromProgramRunByInstalledJdk()
    {
        var port = E2eEnvironment.FreePort();
        var token = "java-e2e-" + Guid.NewGuid().ToString("N")[..8];
        var dir = Path.Combine(_fixture.RunPath, "java-http");
        Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(
            Path.Combine(dir, "Srv.java"),
            "import com.sun.net.httpserver.HttpServer;\n" +
            "import java.io.OutputStream;\n" +
            "import java.net.InetSocketAddress;\n" +
            "import java.nio.charset.StandardCharsets;\n" +
            "public class Srv {\n" +
            "    public static void main(String[] args) throws Exception {\n" +
            "        int port = Integer.parseInt(args[0]);\n" +
            "        String token = args[1];\n" +
            "        HttpServer server = HttpServer.create(new InetSocketAddress(\"127.0.0.1\", port), 0);\n" +
            "        server.createContext(\"/\", exchange -> {\n" +
            "            byte[] body = token.getBytes(StandardCharsets.UTF_8);\n" +
            "            exchange.sendResponseHeaders(200, body.length);\n" +
            "            try (OutputStream os = exchange.getResponseBody()) { os.write(body); }\n" +
            "        });\n" +
            "        server.start();\n" +
            "        Thread.sleep(120000);\n" +
            "    }\n" +
            "}\n",
            new UTF8Encoding(false)).ConfigureAwait(false);

        var psi = new ProcessStartInfo(_fixture.JavaExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dir,
        };
        foreach (var arg in new[] { "--add-modules", "jdk.httpserver", "Srv.java",
                     port.ToString(CultureInfo.InvariantCulture), token })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi);
        process.Should().NotBeNull("java 进程必须能拉起");
        try
        {
            var probe = await E2eEnvironment
                .WaitForHttpAsync(
                    string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/"),
                    string.Empty,
                    TimeSpan.FromSeconds(90))
                .ConfigureAwait(false);

            probe.Status.Should().Be(200, "JDK 起的 HTTP 服务必须能应答；正文：" + CliResult.Clip(probe.Body, 400));
            probe.Body.Should().Contain(token, "正文必须来自程序里那个随机串");
        }
        finally
        {
            // 一定要收尾：留一个 JVM 会占着端口，后续场景会在「地址已在使用」上红。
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
