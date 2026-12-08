using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FlyEnv.E2ETests;

/// <summary>
/// PHP 场景装配：装真 php + 真 nginx，站点指向一个 <c>.php</c> 文件，起两个服务。
/// </summary>
/// <remarks>
/// 关键在"顺序"：nginx 的 <c>fastcgi_pass 127.0.0.1:9000</c> 是死值，PHP 没起来时
/// 请求得到的是 502——那时断言"正文含计算结果"失败，原因却与 PHP 无关。
/// 所以先起 PHP 并<b>等到 9000 可连接</b>，再起 nginx。
/// </remarks>
public sealed class PhpSiteFixture : IAsyncLifetime
{
    /// <summary>隔离运行目录。</summary>
    public string RunPath { get; private set; } = string.Empty;

    /// <summary>站点根目录。</summary>
    public string SiteRoot { get; private set; } = string.Empty;

    /// <summary>已安装的 PHP 版本。</summary>
    public string PhpVersion { get; private set; } = string.Empty;

    /// <summary>站点端口。</summary>
    public int Port { get; private set; }

    /// <summary>站点域名。</summary>
    public string Domain => "e2e-php.test";

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (!E2eGate.Enabled)
            return;

        RunPath = E2eEnvironment.CreateRunPath("php");

        var phpVersions = await FlyEnvCli.FetchVersionsAsync(RunPath, "php").ConfigureAwait(false);
        PhpVersion = FlyEnvCli.PickLatest(phpVersions);
        await FlyEnvCli.InstallAsync(RunPath, "php", PhpVersion).ConfigureAwait(false);

        var nginxVersions = await FlyEnvCli.FetchVersionsAsync(RunPath, "nginx").ConfigureAwait(false);
        var nginxVersion = FlyEnvCli.PickLatest(nginxVersions);
        await FlyEnvCli.InstallAsync(RunPath, "nginx", nginxVersion).ConfigureAwait(false);

        SiteRoot = Path.Combine(RunPath, "www", "php");
        Directory.CreateDirectory(SiteRoot);

        // 20+22 而不是字面 42：只有"被解释器算过"才会得到 42；
        // 返回源码时页面上出现的是 `20+22`，两者可区分。
        await File.WriteAllTextAsync(
            Path.Combine(SiteRoot, "index.php"),
            "<?php echo 'php-exec-' . (20 + 22); ?>",
            new UTF8Encoding(false)).ConfigureAwait(false);
        await File.WriteAllTextAsync(
            Path.Combine(SiteRoot, "version.php"),
            "<?php echo PHP_VERSION; ?>",
            new UTF8Encoding(false)).ConfigureAwait(false);

        Port = E2eEnvironment.FreePort();
        var create = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(2),
            "site", "create", Domain, "--root", SiteRoot,
            "--port", Port.ToString(CultureInfo.InvariantCulture),
            "--php", PhpVersion, "--skip-hosts").ConfigureAwait(false);
        create.EnsureSuccess($"建 PHP 站点 {Domain}（php {PhpVersion}）");

        var startPhp = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(3), "service", "start", "php", PhpVersion).ConfigureAwait(false);
        startPhp.EnsureSuccess($"启动 php {PhpVersion}");

        // nginx 的 fastcgi_pass 写死 9000：PHP 不在这个端口上，后面只会看到 502。
        var listening = await E2eEnvironment.WaitForPortAsync(9000, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        listening.Should().BeTrue(
            "php 必须监听 9000（nginx conf 里的 fastcgi_pass 是 127.0.0.1:9000）。" +
            "启动输出：" + CliResult.Clip(startPhp.All));

        var startNginx = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(3), "service", "start", "nginx", nginxVersion).ConfigureAwait(false);
        var nginxDiagnosis = startNginx.ExitCode == 0
            ? null
            : await ServiceDiagnostics.ExplainNginxAsync(RunPath).ConfigureAwait(false);
        startNginx.EnsureSuccess($"启动 nginx {nginxVersion}", nginxDiagnosis);

        var probe = await E2eEnvironment
            .WaitForHttpAsync($"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}/", Domain, TimeSpan.FromSeconds(60))
            .ConfigureAwait(false);
        probe.Status.Should().Be(
            200,
            "PHP 站点首页应返回 200；502 通常意味着 fastcgi 没连上：" + CliResult.Clip(probe.Body, 600));
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (!E2eGate.Enabled || string.IsNullOrEmpty(RunPath))
            return;
        await FlyEnvCli.RunAsync(RunPath, TimeSpan.FromMinutes(2), "service", "stop", "nginx").ConfigureAwait(false);
        await FlyEnvCli.RunAsync(RunPath, TimeSpan.FromMinutes(2), "service", "stop", "php").ConfigureAwait(false);
        E2eEnvironment.CollectEvidence(RunPath, "php");
        E2eEnvironment.DeleteDirectory(RunPath);
    }

    /// <summary>拼本站 URL。</summary>
    /// <param name="path">路径。</param>
    /// <returns>完整 URL。</returns>
    public string Url(string path) => $"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}{path}";
}

/// <summary>PHP 真链路：脚本必须被<b>执行</b>，而不是当静态文件发给浏览器。</summary>
public sealed class PhpE2eTests : IClassFixture<PhpSiteFixture>
{
    private readonly PhpSiteFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public PhpE2eTests(PhpSiteFixture fixture) => _fixture = fixture;

    /// <summary>
    /// 请求 <c>index.php</c> 必须拿到计算结果。
    /// </summary>
    /// <remarks>
    /// 这条断言同时否掉三种假通过：
    /// ①把 php 当静态文件返回（正文里会出现 <c>&lt;?php</c> 源码）；
    /// ②fastcgi 没连上（502/空白页）；
    /// ③nginx 返回了别的站点内容（正文里没有 <c>php-exec-</c>）。
    /// </remarks>
    [E2eFact]
    public async Task ExecutesPhpScript_InsteadOfServingSource()
    {
        var response = await E2eEnvironment.GetAsync(_fixture.Url("/"), _fixture.Domain).ConfigureAwait(false);

        response.Status.Should().Be(200, CliResult.Clip(response.Body, 600));
        response.Body.Should().Contain(
            "php-exec-42",
            "必须出现计算结果——出现 20+22 说明源码被当静态文件返回，说明 fastcgi 段没生效");
        response.Body.Should().NotContain("<?php", "页面上出现 PHP 源码即为严重缺陷（等于泄漏源码）");
    }

    /// <summary>PHP 运行时版本必须真实可读（证明是解释器产出，不是模板里的常量）。</summary>
    [E2eFact]
    public async Task ReportsRealRuntimeVersion()
    {
        var response = await E2eEnvironment.GetAsync(_fixture.Url("/version.php"), _fixture.Domain).ConfigureAwait(false);

        response.Status.Should().Be(200, CliResult.Clip(response.Body, 600));
        Regex.IsMatch(response.Body, @"^\d+\.\d+\.\d+", RegexOptions.CultureInvariant)
            .Should().BeTrue($"PHP_VERSION 应形如 8.4.28，实际返回：{CliResult.Clip(response.Body, 200)}");
        response.Body.Trim().Should().StartWith(
            _fixture.PhpVersion.Split('.')[0] + ".",
            "运行时主版本应与安装的 PHP 一致，否则服务实际用的不是这个版本");
    }
}
