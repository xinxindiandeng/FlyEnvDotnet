using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// Web 服务器类别的第二个实现：Caddy（nginx 已在 <see cref="WebServerE2eTests"/> 覆盖）。
/// </summary>
/// <remarks>
/// 为什么还要一个 Caddy 场景：nginx 是"读 conf 里的 root"的经典模型，
/// 而 Caddy 走的是 Caddyfile → 配置解析 → 运行态这一整条链路，
/// 产品里由 <c>CaddyfileStartPreparer</c> 负责生成初始配置。
/// 如果只测 nginx，这条链路坏了（生成的文件 Caddy 读不懂）不会有任何信号。
/// <para>
/// 判据特意落在两处**外部可观测**的地方：
/// ① HTTP 正文是我们写进 Caddyfile 的那个随机串 —— 证明配置真的被加载并生效；
/// ② Caddy 的 admin API（默认 localhost:2019）返回的运行态 JSON 里含有我们给的端口 ——
///    证明端口不是"恰好有人在听"，而是这个 Caddy 进程按我们的配置在听。
/// </para>
/// </remarks>
public sealed class CaddyFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "caddy";

    /// <inheritdoc />
    protected override string SceneName => "web-caddy";

    /// <summary>站点端口（随机，避免与 80/443 上的其他东西抢）。</summary>
    public int Port { get; private set; }

    /// <summary>首页正文里的随机标记。</summary>
    public string Token { get; private set; } = string.Empty;

    /// <summary>管理 API 端口（随机分配：默认 2019 可能被上一个场景的 Caddy 占着）。</summary>
    public int AdminPort { get; private set; }

    /// <inheritdoc />
    protected override Task OnInstalledAsync()
    {
        // 端口必须是随机的：Caddyfile 里写死 80 时，CI 上任何占用 80 的进程
        // （IIS / 上一轮没退干净的 nginx）都会让这条用例红在"和产品无关"的原因上。
        Port = E2eEnvironment.FreePort();
        AdminPort = E2eEnvironment.FreePort();
        // 连着要两次随机端口时，内核可能把刚释放的那个再分一次 —— 两个端口相同会让 Caddy 直接起不来。
        while (AdminPort == Port)
            AdminPort = E2eEnvironment.FreePort();
        Token = "caddy-e2e-" + Guid.NewGuid().ToString("N");

        // 自己写 Caddyfile，而不是等 Preparer 生成：Preparer 用的是档案里的 ports[0]=80，
        // 且只在文件不存在时生成——先写一份就能让它跳过，同时把端口换成随机值。
        // admin 也显式指定：默认的 2019 是全局单点，两个 Caddy 实例会抢它。
        var content =
            $$"""
            {
                auto_https off
                admin 127.0.0.1:{{AdminPort.ToString(CultureInfo.InvariantCulture)}}
            }

            :{{Port.ToString(CultureInfo.InvariantCulture)}} {
                respond "{{Token}}"
            }
            """ + Environment.NewLine;

        return File.WriteAllTextAsync(Path.Combine(ModuleRoot(), "Caddyfile"), content, new UTF8Encoding(false));
    }

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        var probe = await WaitForHttpAsync(LocalUrl(Port, "/")).ConfigureAwait(false);
        probe.Status.Should().Be(200, "Caddy 必须按我们写的 Caddyfile 提供服务；正文：" + CliResult.Clip(probe.Body, 600));
    }

    /// <inheritdoc />
    protected override Task<string?> DiagnoseAsync()
    {
        var conf = Path.Combine(ModuleRoot(), "Caddyfile");
        var text = File.Exists(conf) ? File.ReadAllText(conf) : "(Caddyfile 不存在)";
        return Task.FromResult<string?>("Caddyfile 内容：" + CliResult.Clip(text, 800));
    }
}

/// <summary>Caddy 真链路：配置生效、Server 头正确、admin API 里的运行态与配置一致。</summary>
public sealed class WebServerVariantE2eTests : IClassFixture<CaddyFixture>
{
    private readonly CaddyFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public WebServerVariantE2eTests(CaddyFixture fixture) => _fixture = fixture;

    /// <summary>首页必须来自我们写的 Caddyfile，且确实是 Caddy 在应答。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ServesConfiguredSite_AndIdentifiesAsCaddy()
    {
        var probe = await E2eEnvironment.GetAsync(
            Url(_fixture.Port, "/"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(200, CliResult.Clip(probe.Body, 600));
        probe.Body.Should().Contain(
            _fixture.Token,
            "正文必须是 Caddyfile 里那个随机串 —— 出现别的内容说明服务没读我们的配置");

        probe.Header("Server").Should().Contain(
            "Caddy", "应答方必须是 Caddy 本身；实际 Server 头：" + probe.Header("Server"));
    }

    /// <summary>admin API 的运行态必须包含我们给的端口：配置真的进了运行态，而不只是落在文件里。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task AdminApiExposesConfiguredPort()
    {
        var probe = await E2eEnvironment
            .GetAsync(Url(_fixture.AdminPort, "/config/"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(
            200, $"Caddy 的 admin API 必须监听我们指定的 {_fixture.AdminPort.ToString(CultureInfo.InvariantCulture)} 端口；" +
            "正文：" + CliResult.Clip(probe.Body, 600));

        probe.Body.Should().Contain(
            _fixture.Port.ToString(CultureInfo.InvariantCulture),
            "运行态配置里必须出现我们指定的端口 —— 不出现说明 Caddyfile 根本没被解析进运行态");
    }

    private static string Url(int port, string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}{path}");
}
