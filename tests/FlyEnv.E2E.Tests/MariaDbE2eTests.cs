using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// MariaDB 场景的共享装配：装一次、起一次（首次启动自动初始化数据目录）。
/// </summary>
/// <remarks>
/// 为什么值得单独一条：MySQL 已在 <see cref="MySqlE2eTests"/> 覆盖，但 MariaDB 走的是
/// <b>另一条启动准备链</b>（<c>MariadbStartPreparer</c> 生成 my.cnf + 跑 mariadb-install-db），
/// 包内布局、初始化工具名、默认认证都与 MySQL 不同。共用 MiSQL 的用例证明不了这条链。
/// <para>
/// 就绪判据不看端口，而是**真的执行一条 SQL 并要求版本串里出现 MariaDB**：
/// 端口通只说明有进程在听；版本串才说明连上的是 MariaDB 而不是同端口上的 MySQL。
/// </para>
/// </remarks>
public sealed class MariaDbFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "mariadb";

    /// <inheritdoc />
    protected override string SceneName => "db-mariadb";

    /// <summary>产品契约里的默认端口（MariaDbModule.GetConnectionInfo 同值）。</summary>
    public const int Port = 3306;

    /// <inheritdoc />
    protected override TimeSpan ReadyTimeout => TimeSpan.FromMinutes(5);

    /// <inheritdoc />
    protected override TimeSpan StartTimeout => TimeSpan.FromMinutes(15);

    /// <summary>产品解压出来的客户端（新版叫 mariadb.exe，旧包仍是 mysql.exe）。</summary>
    public string ClientExe { get; private set; } = string.Empty;

    /// <summary>客户端连接配置（密码/账号不进命令行）。</summary>
    public string ClientCnf { get; private set; } = string.Empty;

    /// <inheritdoc />
    protected override Task OnInstalledAsync()
    {
        // 递归找而不是拼 bin/：包内 wrapper 层数不稳定（与 E2eEnvironment.FindModuleExecutable 同理）。
        var root = ModuleRoot();
        ClientExe = new[] { "mariadb.exe", "mysql.exe" }
            .Select(name => Directory.GetFiles(root, name, SearchOption.AllDirectories).FirstOrDefault())
            .FirstOrDefault(found => found is not null) ?? string.Empty;
        ClientExe.Should().NotBeEmpty(
            "安装目录下必须有 mariadb.exe 或 mysql.exe；实际一级目录：" +
            CliResult.Clip(string.Join(", ", Directory.GetDirectories(root).Select(Path.GetFileName)), 500));

        // root + 空密码是 mariadb-install-db 的产物（产品不做 MySQL 那种 init-file 复位），
        // 这不是巧合的弱口令，而是本链路的事实；换成错密码只会在后面伪装成"连接失败"。
        ClientCnf = Path.Combine(RunPath, "client.cnf");
        return File.WriteAllTextAsync(ClientCnf,
            $"[client]{Environment.NewLine}user=root{Environment.NewLine}" +
            $"host=127.0.0.1{Environment.NewLine}port={Port.ToString(CultureInfo.InvariantCulture)}{Environment.NewLine}" +
            $"default-character-set=utf8mb4{Environment.NewLine}",
            new UTF8Encoding(false));
    }

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        await WaitForPortAsync(Port).ConfigureAwait(false);

        // 端口通 ≠ 已初始化完：install-db 之后还要建系统表，这期间应答会报错。
        var version = await SqlAsync("SELECT VERSION();").ConfigureAwait(false);
        version.ExitCode.Should().Be(
            0, "必须能连上并执行 SQL；输出：" + CliResult.Clip(version.All, 600));
        version.StdOut.Should().Contain(
            "MariaDB", "连上的必须是 MariaDB；返回其它版本串说明连到了同端口的别的数据库：" +
            CliResult.Clip(version.StdOut, 200));
    }

    /// <inheritdoc />
    protected override async Task<string?> DiagnoseAsync()
    {
        var root = ModuleRoot();
        var data = Path.Combine(root, "data");
        var status = await Cli(TimeSpan.FromSeconds(30), "service", "status", Module).ConfigureAwait(false);
        return $"service status：{CliResult.Clip(status.All, 300)}；" +
               $"data/mysql 存在={Directory.Exists(Path.Combine(data, "mysql"))}；" +
               $"my.cnf 存在={File.Exists(Path.Combine(root, "my.cnf"))}";
    }

    /// <summary>用产品自己装出来的客户端执行一条 SQL。</summary>
    /// <param name="sql">SQL 文本。</param>
    /// <returns>调用结果（不校验退出码，由调用方断言）。</returns>
    /// <remarks>
    /// <c>--defaults-extra-file</c> 必须是命令行上的第一个参数，否则客户端直接报错退出。
    /// </remarks>
    public Task<CliResult> SqlAsync(string sql)
        => E2eEnvironment.RunProcessAsync(
            ClientExe, RunPath, TimeSpan.FromMinutes(3),
            "--defaults-extra-file=" + ClientCnf,
            "-N", "-B", "-e", sql);
}

/// <summary>
/// MariaDB 真链路：装真包 → 首次启动自动初始化 → 用**产品自己装出来的客户端**做增删改查。
/// </summary>
/// <remarks>
/// 判据与 MySQL 同构但落在 MariaDB 自己的链路上：建库建表 → 插入 → 聚合 →
/// 更新后读回真实数值 → 删除 → 复查 → 删库。每步都断言行数据，
/// 只断言"命令成功"的话，一个把 SQL 丢掉的实现也能过。
/// </remarks>
public sealed class MariaDbE2eTests : IClassFixture<MariaDbFixture>
{
    private readonly MariaDbFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public MariaDbE2eTests(MariaDbFixture fixture) => _fixture = fixture;

    /// <summary>建库建表 → 插入 → 查询 → 更新 → 删除 → 复查，每步都断言真实行数据。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task CreateInsertSelectUpdateDelete_EachStepVerified()
    {
        await _fixture.SqlAsync("DROP DATABASE IF EXISTS e2e_crud;").ConfigureAwait(false);

        var create = await _fixture.SqlAsync(
            "CREATE DATABASE e2e_crud CHARACTER SET utf8mb4; " +
            "CREATE TABLE e2e_crud.items (id INT PRIMARY KEY AUTO_INCREMENT, name VARCHAR(50) NOT NULL, qty INT NOT NULL);")
            .ConfigureAwait(false);
        create.EnsureSuccess("建库建表");

        var tables = await _fixture.SqlAsync("SHOW TABLES FROM e2e_crud;").ConfigureAwait(false);
        tables.EnsureSuccess("列出表");
        tables.StdOut.Should().Contain("items", "表必须真的建出来（而不是只返回 0）");

        var insert = await _fixture.SqlAsync(
            "INSERT INTO e2e_crud.items (name, qty) VALUES ('alpha', 1), ('beta', 2);").ConfigureAwait(false);
        insert.EnsureSuccess("插入两行");

        var aggregate = await _fixture.SqlAsync("SELECT COUNT(*), SUM(qty) FROM e2e_crud.items;").ConfigureAwait(false);
        aggregate.EnsureSuccess("聚合查询");
        aggregate.StdOut.Trim().Should().Be("2\t3", "两行、数量合计 3（tab 分隔，-N -B 的固定格式）");

        var update = await _fixture.SqlAsync("UPDATE e2e_crud.items SET qty = qty + 40 WHERE name = 'alpha';")
            .ConfigureAwait(false);
        update.EnsureSuccess("更新 alpha 的数量");

        var updated = await _fixture.SqlAsync("SELECT qty FROM e2e_crud.items WHERE name = 'alpha';")
            .ConfigureAwait(false);
        updated.EnsureSuccess("读回更新后的值");
        updated.StdOut.Trim().Should().Be("41", "1 + 40 = 41，改动必须真的写进去了");

        var delete = await _fixture.SqlAsync("DELETE FROM e2e_crud.items WHERE name = 'beta';").ConfigureAwait(false);
        delete.EnsureSuccess("删除 beta");

        var remaining = await _fixture.SqlAsync("SELECT COUNT(*) FROM e2e_crud.items;").ConfigureAwait(false);
        remaining.EnsureSuccess("统计剩余行");
        remaining.StdOut.Trim().Should().Be("1", "删掉一行后应只剩 1 行");

        var gone = await _fixture.SqlAsync("SELECT COUNT(*) FROM e2e_crud.items WHERE name = 'beta';")
            .ConfigureAwait(false);
        gone.EnsureSuccess("确认 beta 已不存在");
        gone.StdOut.Trim().Should().Be("0", "被删的行不能再被查到");

        var drop = await _fixture.SqlAsync("DROP DATABASE e2e_crud;").ConfigureAwait(false);
        drop.EnsureSuccess("删除测试库");

        var afterDrop = await _fixture.SqlAsync("SHOW DATABASES LIKE 'e2e_crud';").ConfigureAwait(false);
        afterDrop.EnsureSuccess("确认库已删除");
        afterDrop.StdOut.Trim().Should().BeEmpty("库删掉后不该还能列出来");
    }
}
