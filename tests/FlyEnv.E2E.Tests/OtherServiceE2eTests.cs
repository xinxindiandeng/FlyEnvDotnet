using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// 「其他」类别：Tomcat。
/// </summary>
/// <remarks>
/// 为什么是它：Other 分类里只有 tomcat 在真实源上有 Windows 构建
/// （emqx / adguardhome / docker / podman 都返回 0 个版本）。
/// <para>
/// 这个场景同时验证了一条**产品级**能力：Windows 上批处理入口（<c>catalina.bat</c>）
/// 能不能被拉起来。<c>Process.Start</c> 直接起 <c>.bat</c> 会抛 Win32Exception，
/// 所以执行器必须先包一层 <c>cmd.exe</c>；emqx / nacos 这些同样是批处理入口的模块
/// 都依赖这一步。这条用例红了，说明那条路又断了。
/// </para>
/// <para>
/// 判据：把一份带随机 token 的 <c>index.html</c> 放进 <c>webapps/ROOT</c>，
/// 启动后从 8080 取回它。这证明的不是"进程在"，而是
/// "Tomcat 真的把 webapps 当文档根、按部署规则服务了我们的应用"。
/// </para>
/// </remarks>
public sealed class TomcatFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "tomcat";

    /// <inheritdoc />
    protected override string SceneName => "other-tomcat";

    // 首次启动要解包 webapps、起 JVM，比纯二进制服务慢。
    /// <inheritdoc />
    protected override TimeSpan StartTimeout => TimeSpan.FromMinutes(10);

    /// <summary>产品契约里的默认端口。</summary>
    public const int Port = 8080;

    /// <summary>写进 index.html 的随机标记。</summary>
    public string Token { get; private set; } = string.Empty;

    /// <inheritdoc />
    protected override async Task OnInstalledAsync()
    {
        EnsureJavaHome();

        Token = "tomcat-e2e-" + Guid.NewGuid().ToString("N");

        // ROOT 应用目录：官方包里 webapps 是空的，我们自己建 ROOT 并放 index.html。
        // Tomcat 启动时会把 webapps/ROOT 部署成根 context，DefaultServlet 优先返回 index.html。
        var rootApp = Path.Combine(ModuleRoot(), "webapps", "ROOT");
        Directory.CreateDirectory(rootApp);
        await File.WriteAllTextAsync(
            Path.Combine(rootApp, "index.html"),
            $"<!doctype html><meta charset=\"utf-8\"><h1>{Token}</h1>",
            new UTF8Encoding(false)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        var probe = await WaitForHttpAsync(LocalUrl(Port, "/")).ConfigureAwait(false);
        probe.Status.Should().Be(
            200, "Tomcat 的根应用必须返回 200；正文：" + CliResult.Clip(probe.Body, 800));
    }

    /// <inheritdoc />
    protected override Task<string?> DiagnoseAsync()
    {
        var logs = Path.Combine(ModuleRoot(), "logs");
        if (!Directory.Exists(logs))
            return Task.FromResult<string?>("logs 目录不存在（JVM 可能根本没起来）");

        var files = Directory.GetFiles(logs, "*.log")
            .Select(f => $"{Path.GetFileName(f)}({new FileInfo(f).Length}B)");
        return Task.FromResult<string?>(
            "Tomcat 日志：" + CliResult.Clip(string.Join(", ", files), 400) +
            "；JAVA_HOME=" + (System.Environment.GetEnvironmentVariable("JAVA_HOME") ?? "(未设置)"));
    }

    // catalina.bat 要求 JAVA_HOME 或 JRE_HOME 指向 JDK 根；都没设时它直接报错退出。
    // 从 PATH 反推是最省事的兜底（CI 镜像把 java 放在 PATH 上，但未必设 JAVA_HOME）。
    private static void EnsureJavaHome()
    {
        var existing = System.Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(existing) && Directory.Exists(existing))
            return;

        var path = System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!File.Exists(Path.Combine(dir, "java.exe")))
                continue;

            // <home>/bin/java.exe → 上溯一级即 JDK 根。
            var home = Path.GetDirectoryName(dir);
            if (home is not null)
            {
                System.Environment.SetEnvironmentVariable("JAVA_HOME", home);
                return;
            }
        }
    }
}

/// <summary>Tomcat 真链路：批处理入口能被拉起、webapps 部署生效、错误页确实来自 Tomcat。</summary>
public sealed class OtherServiceE2eTests : IClassFixture<TomcatFixture>
{
    private readonly TomcatFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public OtherServiceE2eTests(TomcatFixture fixture) => _fixture = fixture;

    /// <summary>我们放进 webapps/ROOT 的页面必须被真的服务出来。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ServesDeployedWebApp_FromWebappsDirectory()
    {
        var probe = await E2eEnvironment
            .GetAsync(Url("/"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(200, CliResult.Clip(probe.Body, 800));
        probe.Body.Should().Contain(
            _fixture.Token,
            "根应用必须返回我们写进 webapps/ROOT/index.html 的内容 —— " +
            "返回 Tomcat 默认欢迎页说明 webapps 部署没生效；实际：" + CliResult.Clip(probe.Body, 800));
    }

    /// <summary>不存在的路径必须由 Tomcat 自己回 404（错误页带版本号）。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task UnknownPath_IsAnsweredByTomcatItself()
    {
        var missing = "absent-" + Guid.NewGuid().ToString("N")[..8];
        var probe = await E2eEnvironment
            .GetAsync(Url("/" + missing), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(404, "不存在的路径必须 404；实际：" + CliResult.Clip(probe.Body, 600));
        probe.Body.Should().Contain(
            "Apache Tomcat",
            "404 页面必须由 Tomcat 生成（默认错误页带产品名）——" +
            "不含它说明应答方不是 Tomcat；实际：" + CliResult.Clip(probe.Body, 600));
    }

    private static string Url(string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{TomcatFixture.Port}{path}");
}
