using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FlyEnv.E2ETests;

/// <summary>
/// phpMyAdmin 场景的共享装配：装 php/nginx/mysql/phpmyadmin → 起 mysql → 灌种子数据 →
/// 起 php → 建站（自动生成 config.inc.php）→ 起 nginx → 等首页 200。
/// </summary>
/// <remarks>
/// 为什么用 <see cref="IClassFixture{T}"/> 而不是把 <see cref="IAsyncLifetime"/> 挂在测试类上：
/// 后者在 xUnit 里是「**每条用例**各跑一次」，四条用例就要把 mysql 重新 <c>--initialize</c> 四次
/// （每次 20~25 秒，外加三次多余的解压与建站）。
/// <para>
/// 能不能共享取决于四条用例之间有没有互相破坏的耦合，逐条看：①读配置与首页、②登录看库列表、
/// ③插入自己命名的行 —— 三条都只读或不影响别人；④UPDATE 再 DELETE 的只有 <c>name='seed'</c>
/// 这一行，而种子行只有它自己用。所以共享安全。
/// 反例见 <see cref="WebServerLifecycleE2eTests"/>：那里两条用例会互相关掉对方的服务，必须各起一份。
/// </para>
/// </remarks>
public sealed class PhpMyAdminFixture : IAsyncLifetime
{
    /// <summary>phpMyAdmin 待访问的库（种子数据写在这里）。</summary>
    public const string DbName = "pma_e2e";

    /// <summary>建站用的域名（只用于 Host 头，不写 hosts）。</summary>
    public const string PmaDomain = "phpmyadmin.test";

    /// <summary>phpMyAdmin 的 config 里写死的库端口。</summary>
    private const int DbPort = 3306;

    /// <summary>隔离运行目录。</summary>
    public string RunPath { get; private set; } = string.Empty;

    /// <summary>phpMyAdmin 解压目录（config.inc.php 在这里生成）。</summary>
    public string PmaRoot { get; private set; } = string.Empty;

    /// <summary>本次安装的 php 版本。</summary>
    public string PhpVersion { get; private set; } = string.Empty;

    /// <summary>本次安装的 mysql 版本。</summary>
    public string MysqlVersion { get; private set; } = string.Empty;

    /// <summary>产品自己装的 mysql 客户端（核对库内真实数据的唯一可信手段）。</summary>
    public string ClientExe { get; private set; } = string.Empty;

    /// <summary>客户端默认参数文件（凭据与端口）。</summary>
    public string ClientCnf { get; private set; } = string.Empty;

    /// <summary>本站点被分配到的端口。</summary>
    public int Port { get; private set; }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (!E2eGate.Enabled)
            return;

        RunPath = E2eEnvironment.CreateRunPath("pma");

        var phpVersions = await FlyEnvCli.FetchVersionsAsync(RunPath, "php").ConfigureAwait(false);
        PhpVersion = FlyEnvCli.PickLatest(phpVersions);
        await FlyEnvCli.InstallAsync(RunPath, "php", PhpVersion).ConfigureAwait(false);

        var nginxVersions = await FlyEnvCli.FetchVersionsAsync(RunPath, "nginx").ConfigureAwait(false);
        var nginxVersion = FlyEnvCli.PickLatest(nginxVersions);
        await FlyEnvCli.InstallAsync(RunPath, "nginx", nginxVersion).ConfigureAwait(false);

        var mysqlVersions = await FlyEnvCli.FetchVersionsAsync(RunPath, "mysql").ConfigureAwait(false);
        MysqlVersion = FlyEnvCli.PickLatest(mysqlVersions);
        await FlyEnvCli.InstallAsync(RunPath, "mysql", MysqlVersion).ConfigureAwait(false);

        var pmaVersions = await FlyEnvCli.FetchVersionsAsync(RunPath, "phpmyadmin").ConfigureAwait(false);
        var pmaVersion = FlyEnvCli.PickLatest(pmaVersions);
        await FlyEnvCli.InstallAsync(RunPath, "phpmyadmin", pmaVersion).ConfigureAwait(false);

        PmaRoot = E2eEnvironment.FindModuleDirectoryWith(RunPath, "phpmyadmin", "config.sample.inc.php");

        ClientExe = E2eEnvironment.FindModuleExecutable(RunPath, "mysql", "mysql.exe");
        ClientCnf = Path.Combine(RunPath, "client.cnf");
        await File.WriteAllTextAsync(
            ClientCnf,
            $"[client]{Environment.NewLine}user=root{Environment.NewLine}password=root{Environment.NewLine}" +
            $"host=127.0.0.1{Environment.NewLine}port={DbPort.ToString(CultureInfo.InvariantCulture)}{Environment.NewLine}",
            new UTF8Encoding(false)).ConfigureAwait(false);

        // ① MySQL 先立住，并准备一份"phpMyAdmin 应该看得到"的数据。
        var startMysql = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(15), "service", "start", "mysql", MysqlVersion).ConfigureAwait(false);
        startMysql.EnsureSuccess($"启动 mysql {MysqlVersion}");
        (await E2eEnvironment.WaitForPortAsync(DbPort, TimeSpan.FromMinutes(3)).ConfigureAwait(false))
            .Should().BeTrue("mysql 必须监听 3306（phpMyAdmin 的 config 里写的就是这个端口）");

        var seed = await SqlAsync(
            "CREATE DATABASE IF NOT EXISTS " + DbName + "; " +
            "CREATE TABLE IF NOT EXISTS " + DbName + ".items (id INT PRIMARY KEY AUTO_INCREMENT, name VARCHAR(50), qty INT); " +
            "DELETE FROM " + DbName + ".items; " +
            "INSERT INTO " + DbName + ".items (name, qty) VALUES ('seed', 7);").ConfigureAwait(false);
        seed.EnsureSuccess("准备 phpMyAdmin 待访问的数据");

        // ② PHP 再立住（nginx 的 fastcgi_pass 写死 9000）。
        var startPhp = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(3), "service", "start", "php", PhpVersion).ConfigureAwait(false);
        startPhp.EnsureSuccess($"启动 php {PhpVersion}");
        (await E2eEnvironment.WaitForPortAsync(9000, TimeSpan.FromMinutes(2)).ConfigureAwait(false))
            .Should().BeTrue("php 必须监听 9000。启动输出：" + CliResult.Clip(startPhp.All));

        // ③ 建站：这一步内部会生成 config.inc.php（协调器负责，CLI 与桌面同一条路径）。
        Port = E2eEnvironment.FreePort();
        var create = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(2),
            "site", "create", PmaDomain, "--root", PmaRoot,
            "--port", Port.ToString(CultureInfo.InvariantCulture),
            "--php", PhpVersion, "--skip-hosts").ConfigureAwait(false);
        create.EnsureSuccess($"建 phpMyAdmin 站点 {PmaDomain}");

        var startNginx = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(3), "service", "start", "nginx", nginxVersion).ConfigureAwait(false);
        startNginx.EnsureSuccess($"启动 nginx {nginxVersion}");

        var probe = await E2eEnvironment
            .WaitForHttpAsync(Url("/index.php"), PmaDomain, TimeSpan.FromSeconds(90)).ConfigureAwait(false);
        probe.Status.Should().Be(
            200,
            "phpMyAdmin 首页应返回 200；502=fastcgi 没连上，500/白屏多为 PHP 侧错误：" + CliResult.Clip(probe.Body, 800));
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (!E2eGate.Enabled || string.IsNullOrEmpty(RunPath))
            return;
        await FlyEnvCli.RunAsync(RunPath, TimeSpan.FromMinutes(2), "service", "stop", "nginx").ConfigureAwait(false);
        await FlyEnvCli.RunAsync(RunPath, TimeSpan.FromMinutes(2), "service", "stop", "php").ConfigureAwait(false);
        await FlyEnvCli.RunAsync(RunPath, TimeSpan.FromMinutes(2), "service", "stop", "mysql").ConfigureAwait(false);
        E2eEnvironment.CollectEvidence(RunPath, "pma");
        E2eEnvironment.DeleteDirectory(RunPath);
    }

    /// <summary>用产品自带的 mysql 客户端直连执行 SQL（<c>-N -B</c>：只要数据，不要表头）。</summary>
    /// <param name="sql">SQL 文本。</param>
    /// <returns>调用结果。</returns>
    public Task<CliResult> SqlAsync(string sql)
        => E2eEnvironment.RunProcessAsync(
            ClientExe, RunPath, TimeSpan.FromMinutes(3),
            "--defaults-extra-file=" + ClientCnf, "-N", "-B", "-e", sql);

    /// <summary>拼本站点 URL。</summary>
    /// <param name="path">路径（含前导斜杠）。</param>
    /// <returns>绝对 URL。</returns>
    public string Url(string path)
        => $"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}{path}";
}

/// <summary>
/// phpMyAdmin 全链路：配置能自动生成 → 能登录 → 能读到库里的数据 → 能通过它增删改查。
/// </summary>
/// <remarks>
/// <b>判据设计（这是本文件最重要的部分）</b>：不靠"页面返回 200"或"页面上有 phpMyAdmin 字样"
/// 就宣布通过。每一次通过 phpMyAdmin 提交的写操作，都用<b>产品自己装的 mysql 客户端直连</b>
/// 去核对库里的真实行数据。理由：phpMyAdmin 的错误页也常常是 200，
/// 只有"库里多了一行"能证明"这次操作真的落到了 MySQL"。
/// <para>
/// 三条依赖链必须先立住，否则失败原因会被误读：
/// ①MySQL 起来（否则登录页报 cannot connect）；②PHP 起来并监听 9000（否则页面变源码/502）；
/// ③站点 config.inc.php 已生成（建站时自动做，缺它 phpMyAdmin 5.x 直接报配置缺失）。
/// 这三条都在 <see cref="PhpMyAdminFixture"/> 的装配里，四条用例共享同一份。
/// </para>
/// </remarks>
public sealed class PhpMyAdminE2eTests : IClassFixture<PhpMyAdminFixture>
{
    private const string DbName = PhpMyAdminFixture.DbName;
    private const string PmaDomain = PhpMyAdminFixture.PmaDomain;

    private readonly PhpMyAdminFixture _f;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public PhpMyAdminE2eTests(PhpMyAdminFixture fixture) => _f = fixture;

    /// <summary>配置自动生成 + 登录页可渲染（初始化这一环成立）。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ConfigIsGenerated_AndLoginPageRenders()
    {
        var configPath = Path.Combine(_f.PmaRoot, "config.inc.php");
        File.Exists(configPath).Should().BeTrue(
            $"建站时应自动生成 {configPath}；缺失会让 phpMyAdmin 5.x 直接报「配置缺失」");

        var config = await File.ReadAllTextAsync(configPath).ConfigureAwait(false);
        config.Should().Contain("127.0.0.1", "配置连的是本机 MySQL");
        config.Should().Contain("3306", "配置里的端口必须是 3306");
        config.Should().Contain("blowfish_secret", "cookie 认证必须有 non-empty blowfish_secret，否则登录页报错");

        var page = await E2eEnvironment.GetAsync(_f.Url("/index.php"), PmaDomain).ConfigureAwait(false);
        page.Status.Should().Be(200, CliResult.Clip(page.Body, 600));
        page.Body.Should().Contain("phpMyAdmin", "页面必须是 phpMyAdmin，而不是 nginx 默认页/目录列表");
        page.Body.Should().Contain("pma_password", "必须渲染出密码输入框（登录表单存在，说明配置已生效）");
        ExtractToken(page.Body).Should().NotBeNullOrWhiteSpace("登录表单必须带 CSRF token，否则后续登录必然被拒");
    }

    /// <summary>用 root/root 登录成功，并在页面上看到产品准备的那个库（证明真的连上了 MySQL）。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task LogsIn_AndSeesTheDatabase()
    {
        using var session = await LoginAsync().ConfigureAwait(false);

        var home = await session.GetAsync(_f.Url("/index.php"), PmaDomain).ConfigureAwait(false);
        home.Status.Should().Be(200, HttpSession.Describe(home));
        home.Body.Should().NotContain(
            "pma_password", "登录后不该再出现密码输入框（出现即为掉回登录页）");
        home.Body.Should().Contain(
            DbName,
            "左侧库列表里应出现 " + DbName + " —— 这是「phpMyAdmin 真的读到了 MySQL」的证据");
    }

    /// <summary>通过 phpMyAdmin 插入一行，再用 mysql 客户端直连核对（证明"经它操作库"这件事成立）。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task InsertViaPma_LandsInDatabase()
    {
        using var session = await LoginAsync().ConfigureAwait(false);

        var name = "pma-insert-" + Guid.NewGuid().ToString("N")[..8];
        await ExecSqlAsync(
            session,
            $"INSERT INTO {DbName}.items (name, qty) VALUES ('{name}', 100);").ConfigureAwait(false);

        var actual = await _f.SqlAsync(
            $"SELECT qty FROM {DbName}.items WHERE name = '{name}';").ConfigureAwait(false);
        actual.EnsureSuccess("直连核对插入结果");
        actual.StdOut.Trim().Should().Be(
            "100",
            $"phpMyAdmin 提交的 INSERT 必须真的写进库；查到的是「{actual.StdOut.Trim()}」");
    }

    /// <summary>通过 phpMyAdmin 更新与删除，同样直连核对。</summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 只动 <c>name='seed'</c> 这一行（装配时插入，qty=7）。别的用例都不碰它，
    /// 所以这条用例可以和其他三条共享同一份装配 —— 这也是本类能用 IClassFixture 的前提。
    /// </remarks>
    [E2eFact]
    public async Task UpdateAndDeleteViaPma_LandInDatabase()
    {
        using var session = await LoginAsync().ConfigureAwait(false);

        await ExecSqlAsync(session, $"UPDATE {DbName}.items SET qty = 200 WHERE name = 'seed';")
            .ConfigureAwait(false);
        var afterUpdate = await _f.SqlAsync($"SELECT qty FROM {DbName}.items WHERE name = 'seed';")
            .ConfigureAwait(false);
        afterUpdate.EnsureSuccess("直连核对更新结果");
        afterUpdate.StdOut.Trim().Should().Be("200", "UPDATE 必须真的改到行；仍为 7 说明语句没执行");

        await ExecSqlAsync(session, $"DELETE FROM {DbName}.items WHERE name = 'seed';").ConfigureAwait(false);
        var afterDelete = await _f.SqlAsync($"SELECT COUNT(*) FROM {DbName}.items WHERE name = 'seed';")
            .ConfigureAwait(false);
        afterDelete.EnsureSuccess("直连核对删除结果");
        afterDelete.StdOut.Trim().Should().Be("0", "DELETE 必须真的删掉行；仍为 1 说明语句没执行");
    }

    // 登录：抓 CSRF token → POST 凭据 → 用"是否离开登录页 + 是否拿到 session cookie"双判据。
    private async Task<HttpSession> LoginAsync()
    {
        var session = new HttpSession();
        var page = await session.GetAsync(_f.Url("/index.php"), PmaDomain).ConfigureAwait(false);
        page.Status.Should().Be(200, HttpSession.Describe(page));

        var token = ExtractToken(page.Body) ?? string.Empty;
        token.Should().NotBeNullOrWhiteSpace("登录页必须给出 CSRF token：" + CliResult.Clip(page.Body, 600));

        var login = await session.PostFormAsync(_f.Url("/index.php"), PmaDomain, new Dictionary<string, string>
        {
            ["pma_username"] = "root",
            ["pma_password"] = "root",
            ["server"] = "1",
            ["target"] = "index.php",
            ["token"] = token,
        }).ConfigureAwait(false);

        login.Body.Should().NotContain(
            "pma_password",
            "登录后不该还是登录页；仍是登录页说明凭据被拒：" + HttpSession.Describe(login));
        session.CookieNames.Should().Contain(
            name => name.Contains("phpMyAdmin", StringComparison.OrdinalIgnoreCase),
            "登录成功必须下发 phpMyAdmin 会话 cookie；实际 cookie：" + string.Join(",", session.CookieNames));
        return session;
    }

    // 通过 phpMyAdmin 提交 SQL：5.x 有两个入口（legacy import.php / route=/import），
    // 依次尝试。这里**只负责提交**，效果由调用方直连核对——所以不在这里做"成功"判断，
    // 避免把"哪个入口返回了什么"当成结论。
    private async Task ExecSqlAsync(HttpSession session, string sql)
    {
        var landing = await session.GetAsync(_f.Url("/index.php?db=" + DbName), PmaDomain).ConfigureAwait(false);
        var token = ExtractToken(landing.Body) ?? string.Empty;

        var form = new Dictionary<string, string>
        {
            ["db"] = DbName,
            ["table"] = "items",
            ["sql_query"] = sql,
            ["token"] = token,
            ["ajax_request"] = "false",
        };

        var legacy = await session.PostFormAsync(_f.Url("/import.php"), PmaDomain, form).ConfigureAwait(false);
        if (!LooksFailed(legacy))
            return;

        var routed = await session.PostFormAsync(_f.Url("/index.php?route=/import"), PmaDomain, form).ConfigureAwait(false);
        if (LooksFailed(routed))
        {
            throw new InvalidOperationException(
                "两个 SQL 提交入口都失败。" + Environment.NewLine +
                "import.php：" + HttpSession.Describe(legacy) + Environment.NewLine +
                "route=/import：" + HttpSession.Describe(routed) + Environment.NewLine +
                "SQL：" + sql);
        }
    }

    // "看不上失败"而不是"判定成功"：302 代表已执行并跳转；200 时要排除错误页。
    private static bool LooksFailed(HttpProbe probe)
        => probe.Status >= 400
           || probe.Body.Contains("Fatal error", StringComparison.OrdinalIgnoreCase)
           || probe.Body.Contains("Access denied", StringComparison.OrdinalIgnoreCase)
           || probe.Body.Contains("You have an error in your SQL syntax", StringComparison.OrdinalIgnoreCase);

    private static string? ExtractToken(string html)
    {
        var match = Regex.Match(html, "name=\"token\"\\s+value=\"([^\"]+)\"", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }
}
