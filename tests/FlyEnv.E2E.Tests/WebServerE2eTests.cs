using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// Web 场景的共享装配：装一次 nginx、建一次站点、起一次服务，供多个只读断言复用。
/// </summary>
/// <remarks>
/// 为什么用 fixture 而不是每条用例自己装一遍：nginx 要下载真实包（数 MB），
/// 6 条用例各装一次等于把 CI 时间花在重复下载上，而重复的安装过程本身不提供新的证据。
/// 破坏性动作（改端口、删站点）不放在这里——它们会改动共享状态，另起一个类。
/// </remarks>
public sealed class WebSiteFixture : IAsyncLifetime
{
    /// <summary>隔离运行目录。</summary>
    public string RunPath { get; private set; } = string.Empty;

    /// <summary>站点根目录（用例往这里放/读文件）。</summary>
    public string SiteRoot { get; private set; } = string.Empty;

    /// <summary>站点域名。</summary>
    public string Domain => "e2e-web.test";

    /// <summary>站点端口。</summary>
    public int Port { get; private set; }

    /// <summary>已安装的 nginx 版本。</summary>
    public string Version { get; private set; } = string.Empty;

    /// <summary>首页正文里的随机标记（证明响应来自我们写的文件）。</summary>
    public string Token { get; private set; } = string.Empty;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (!E2eGate.Enabled)
            return;

        RunPath = E2eEnvironment.CreateRunPath("web");
        var versions = await FlyEnvCli.FetchVersionsAsync(RunPath, "nginx").ConfigureAwait(false);
        Version = FlyEnvCli.PickLatest(versions);
        await FlyEnvCli.InstallAsync(RunPath, "nginx", Version).ConfigureAwait(false);

        Token = "flyenv-e2e-" + Guid.NewGuid().ToString("N");
        SiteRoot = Path.Combine(RunPath, "www", "web");
        Directory.CreateDirectory(SiteRoot);
        await File.WriteAllTextAsync(
            Path.Combine(SiteRoot, "index.html"),
            $"<!doctype html><meta charset=\"utf-8\"><h1>{Token}</h1>", Encoding.UTF8).ConfigureAwait(false);
        await File.WriteAllTextAsync(
            Path.Combine(SiteRoot, "style.css"), "body{color:#123456}", Encoding.UTF8).ConfigureAwait(false);

        // 拦截规则要靠"文件确实存在"才有意义：文件不存在时 404 是 nginx 的默认行为，
        // 那样测不出 location 规则到底有没有写进 conf。
        await File.WriteAllTextAsync(Path.Combine(SiteRoot, ".env"), "SECRET_E2E_MUST_NOT_LEAK\n", Encoding.UTF8)
            .ConfigureAwait(false);
        Directory.CreateDirectory(Path.Combine(SiteRoot, ".git"));
        await File.WriteAllTextAsync(Path.Combine(SiteRoot, ".git", "config"), "[core]\n", Encoding.UTF8)
            .ConfigureAwait(false);

        Port = E2eEnvironment.FreePort();

        // 顺序同用户真实操作：先建站（conf 落盘）→ 再起服务（启动即加载）。
        var create = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(2),
            "site", "create", Domain, "--root", SiteRoot, "--port",
            Port.ToString(CultureInfo.InvariantCulture), "--skip-hosts").ConfigureAwait(false);
        create.EnsureSuccess($"建站 {Domain}");

        var start = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(3), "service", "start", "nginx", Version).ConfigureAwait(false);
        // 失败才去取证：成功时多跑一遍 nginx -t 纯属浪费。
        var diagnosis = start.ExitCode == 0 ? null : await ServiceDiagnostics.ExplainNginxAsync(RunPath).ConfigureAwait(false);
        start.EnsureSuccess($"启动 nginx {Version}", diagnosis);

        // 等首页真的可服务，避免每条用例各自等一遍。
        var probe = await E2eEnvironment
            .WaitForHttpAsync(Url("/"), Domain, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        probe.Status.Should().Be(200, "站点起来了才轮到断言细节：" + CliResult.Clip(probe.Body));
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (!E2eGate.Enabled || string.IsNullOrEmpty(RunPath))
            return;
        await FlyEnvCli.RunAsync(RunPath, TimeSpan.FromMinutes(2), "service", "stop", "nginx").ConfigureAwait(false);
        E2eEnvironment.CollectEvidence(RunPath, "web");
        E2eEnvironment.DeleteDirectory(RunPath);
    }

    /// <summary>拼本站 URL。</summary>
    /// <param name="path">路径。</param>
    /// <returns>完整 URL。</returns>
    public string Url(string path) => $"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}{path}";

    /// <summary>站点 conf 路径。</summary>
    /// <returns>绝对路径。</returns>
    public string ConfPath() => Path.Combine(RunPath, "vhost", "nginx", Domain + ".conf");
}

/// <summary>Web 服务器只读断言：正文来源、拦截规则、缓存头、站点日志。</summary>
public sealed class WebServerE2eTests : IClassFixture<WebSiteFixture>
{
    private readonly WebSiteFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public WebServerE2eTests(WebSiteFixture fixture) => _fixture = fixture;

    /// <summary>首页正文必须是我们写下的内容（证明 root 指对了、请求真的落到本站点）。</summary>
    [E2eFact]
    public async Task ServesRealContent_FromConfiguredRoot()
    {
        var root = await E2eEnvironment.GetAsync(_fixture.Url("/"), _fixture.Domain).ConfigureAwait(false);

        root.Status.Should().Be(200, CliResult.Clip(root.Body));
        root.Body.Should().Contain(
            _fixture.Token,
            "首页必须来自我们写的 index.html —— 这一条把「端口在听」升级成「服务的是这个目录」");
    }

    /// <summary>点文件与 VCS 目录必须被拦下（conf 里的 location 规则真的生效）。</summary>
    [E2eFact]
    public async Task BlocksDotEnvAndGit_With404()
    {
        var env = await E2eEnvironment.GetAsync(_fixture.Url("/.env"), _fixture.Domain).ConfigureAwait(false);
        env.Status.Should().Be(404, $"文件存在却返回 200 就意味着泄漏；正文：{CliResult.Clip(env.Body, 300)}");

        var git = await E2eEnvironment.GetAsync(_fixture.Url("/.git/config"), _fixture.Domain).ConfigureAwait(false);
        git.Status.Should().Be(404, $"同上：.git/ 下的文件不可下载；正文：{CliResult.Clip(git.Body, 300)}");
    }

    /// <summary>静态资源带缓存头（expires 规则生效，而不是只返回 200）。</summary>
    [E2eFact]
    public async Task StaticAssets_CarryCacheHeaders()
    {
        var css = await E2eEnvironment.GetAsync(_fixture.Url("/style.css"), _fixture.Domain).ConfigureAwait(false);

        css.Status.Should().Be(200, CliResult.Clip(css.Body, 300));
        css.Body.Should().Contain("#123456", "返回的必须是那个文件的内容");
        css.Header("Cache-Control").Should().Contain(
            "max-age=43200", "css/js 的 expires 12h 规则应当生效；实际头：" + css.Header("Cache-Control"));
    }

    /// <summary>站点有独立 access_log（按域名分开写，而不是全混进 nginx 全局日志）。</summary>
    [E2eFact]
    public async Task WritesPerSiteAccessLog()
    {
        var probe = await E2eEnvironment.GetAsync(_fixture.Url("/"), _fixture.Domain).ConfigureAwait(false);
        probe.Status.Should().Be(200, CliResult.Clip(probe.Body, 300));

        var logPath = Path.Combine(_fixture.RunPath, "vhost", "logs", _fixture.Domain + ".log");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline && !(File.Exists(logPath) && new FileInfo(logPath).Length > 0))
            await Task.Delay(300).ConfigureAwait(false);

        File.Exists(logPath).Should().BeTrue($"站点日志应落在 {logPath}（缺目录会让 nginx 拒绝启动）");
        // nginx 一直握着这个文件的写句柄：必须按「读写共享」打开，否则 Windows 直接报占用。
        var content = await E2eEnvironment.ReadSharedTextAsync(logPath).ConfigureAwait(false);
        content.Should().Contain("GET /", "日志里必须有刚才那次请求的记录");
    }
}

/// <summary>
/// Web 服务器破坏性链路：改端口后新端口生效、删站点后 conf 与日志被清理。
/// </summary>
/// <remarks>
/// 单独一个类（独立运行目录）：这些动作会改变站点定义，放进共享 fixture 会污染其他断言。
/// </remarks>
public sealed class WebServerLifecycleE2eTests : IAsyncLifetime
{
    private string _runPath = string.Empty;
    private string _siteRoot = string.Empty;
    private string _version = string.Empty;
    private int _port;
    private const string Domain = "e2e-life.test";

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (!E2eGate.Enabled)
            return;

        _runPath = E2eEnvironment.CreateRunPath("web-life");
        var versions = await FlyEnvCli.FetchVersionsAsync(_runPath, "nginx").ConfigureAwait(false);
        _version = FlyEnvCli.PickLatest(versions);
        await FlyEnvCli.InstallAsync(_runPath, "nginx", _version).ConfigureAwait(false);

        _siteRoot = Path.Combine(_runPath, "www", "life");
        Directory.CreateDirectory(_siteRoot);
        await File.WriteAllTextAsync(Path.Combine(_siteRoot, "index.html"), "<h1>life</h1>", Encoding.UTF8)
            .ConfigureAwait(false);

        _port = E2eEnvironment.FreePort();
        var create = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(2),
            "site", "create", Domain, "--root", _siteRoot, "--port",
            _port.ToString(CultureInfo.InvariantCulture), "--skip-hosts").ConfigureAwait(false);
        create.EnsureSuccess($"建站 {Domain}");

        var start = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(3), "service", "start", "nginx", _version).ConfigureAwait(false);
        var diagnosis = start.ExitCode == 0 ? null : await ServiceDiagnostics.ExplainNginxAsync(_runPath).ConfigureAwait(false);
        start.EnsureSuccess($"启动 nginx {_version}", diagnosis);
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (!E2eGate.Enabled || string.IsNullOrEmpty(_runPath))
            return;
        await FlyEnvCli.RunAsync(_runPath, TimeSpan.FromMinutes(2), "service", "stop", "nginx").ConfigureAwait(false);
        E2eEnvironment.CollectEvidence(_runPath, "web-life");
        E2eEnvironment.DeleteDirectory(_runPath);
    }

    /// <summary>改端口必须真的在新端口上服务，conf 也要随之改写。</summary>
    [E2eFact]
    public async Task PortChange_TakesEffectOnNewPort()
    {
        _ = await E2eEnvironment.WaitForHttpAsync(Url(_port, "/"), Domain, TimeSpan.FromSeconds(60))
            .ConfigureAwait(false);

        var newPort = E2eEnvironment.FreePort();
        newPort.Should().NotBe(_port, "端口探测给出了同一个端口，这条用例就证明不了任何事");

        var update = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(2),
            "site", "update", Domain, "--port", newPort.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        update.EnsureSuccess($"改端口 {_port.ToString(CultureInfo.InvariantCulture)} → {newPort.ToString(CultureInfo.InvariantCulture)}");

        var moved = await E2eEnvironment
            .WaitForHttpAsync(Url(newPort, "/"), Domain, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        moved.Status.Should().Be(200, "新端口必须真的在服务——「命令返回 0」不等于「配置生效」");

        var conf = await File.ReadAllTextAsync(ConfPath()).ConfigureAwait(false);
        conf.Should().Contain(
            $"listen {newPort.ToString(CultureInfo.InvariantCulture)}",
            "conf 里的 listen 必须已改成新端口；实际 conf：" + CliResult.Clip(conf, 800));

        _port = newPort;
    }

    /// <summary>删站点后 conf 消失，但用户网站文件保留。</summary>
    [E2eFact]
    public async Task DeleteSite_RemovesConfKeepsRoot()
    {
        File.Exists(ConfPath()).Should().BeTrue("删之前的先决条件：conf 存在");

        var delete = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(2), "site", "delete", Domain, "--skip-hosts").ConfigureAwait(false);
        delete.EnsureSuccess($"删除站点 {Domain}");

        File.Exists(ConfPath()).Should().BeFalse("conf 必须被移除，否则 nginx 仍会加载幽灵站点");
        Directory.Exists(_siteRoot).Should().BeTrue("删站点只清配置，不能删用户的网站目录");

        var list = await FlyEnvCli.RunAsync(_runPath, TimeSpan.FromMinutes(1), "site", "list").ConfigureAwait(false);
        list.EnsureSuccess("列出站点");
        list.StdOut.Should().NotContain(Domain, "站点库里不该再有这条记录");
    }

    private static string Url(int port, string path)
        => $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}{path}";

    private string ConfPath() => Path.Combine(_runPath, "vhost", "nginx", Domain + ".conf");
}
