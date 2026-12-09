using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// MySQL 场景的共享装配：装一次、起一次，供两条用例复用。
/// </summary>
/// <remarks>
/// 为什么从"测试类自己实现 <see cref="IAsyncLifetime"/> 改成 fixture"：
/// 挂在测试类上的 <see cref="IAsyncLifetime"/> 是**每条用例**各跑一遍 Initialize/Dispose，
/// 于是同一个 ~250MB 的包要下两次、<c>--initialize</c> 两次、起停各两次。
/// 实测代价不只是一倍耗时——e2e 唯一一次真实失败就落在第二次安装上：
/// 重复的下载是一次额外的失败机会，却不提供任何新证据（第一次已经证明"能装能起"）。
/// </remarks>
public sealed class MySqlFixture : IAsyncLifetime
{
    /// <summary>产品契约里的默认端口（见类注释）。</summary>
    public const int Port = 3306;

    /// <summary>隔离运行目录。</summary>
    public string RunPath { get; private set; } = string.Empty;

    /// <summary>已安装的 mysql 版本。</summary>
    public string Version { get; private set; } = string.Empty;

    /// <summary>产品解压出来的客户端（断言用它，而不是第三方驱动）。</summary>
    public string ClientExe { get; private set; } = string.Empty;

    /// <summary>客户端连接配置（密码不进命令行）。</summary>
    public string ClientCnf { get; private set; } = string.Empty;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (!E2eGate.Enabled)
            return;

        RunPath = E2eEnvironment.CreateRunPath("mysql");
        var versions = await FlyEnvCli.FetchVersionsAsync(RunPath, "mysql").ConfigureAwait(false);
        Version = FlyEnvCli.PickLatest(versions);
        await FlyEnvCli.InstallAsync(RunPath, "mysql", Version).ConfigureAwait(false);

        ClientExe = E2eEnvironment.FindModuleExecutable(RunPath, "mysql", "mysql.exe");

        ClientCnf = Path.Combine(RunPath, "client.cnf");
        await File.WriteAllTextAsync(
            ClientCnf,
            $"[client]{Environment.NewLine}user=root{Environment.NewLine}password=root{Environment.NewLine}" +
            $"host=127.0.0.1{Environment.NewLine}port={Port.ToString(CultureInfo.InvariantCulture)}{Environment.NewLine}" +
            $"default-character-set=utf8mb4{Environment.NewLine}",
            new UTF8Encoding(false)).ConfigureAwait(false);

        // 首次启动要跑 --initialize（建系统表），比普通启动慢得多，超时给足。
        var start = await FlyEnvCli.RunAsync(
            RunPath, TimeSpan.FromMinutes(15), "service", "start", "mysql", Version).ConfigureAwait(false);
        start.EnsureSuccess($"启动 mysql {Version}");

        var listening = await E2eEnvironment.WaitForPortAsync(Port, TimeSpan.FromMinutes(3)).ConfigureAwait(false);
        listening.Should().BeTrue(
            $"mysql 必须监听 {Port.ToString(CultureInfo.InvariantCulture)}。启动输出：" + CliResult.Clip(start.All));

        // 端口通了不等于能认证（初始化可能没完成）：用一次真实查询确认服务就绪。
        var ping = await SqlAsync("SELECT 1;").ConfigureAwait(false);
        ping.EnsureSuccess("连接 mysql 并执行 SELECT 1");
        ping.StdOut.Trim().Should().Be("1", "SELECT 1 必须返回 1；返回其它说明连到了别的实例");
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (!E2eGate.Enabled || string.IsNullOrEmpty(RunPath))
            return;
        await FlyEnvCli.RunAsync(RunPath, TimeSpan.FromMinutes(2), "service", "stop", "mysql").ConfigureAwait(false);
        E2eEnvironment.CollectEvidence(RunPath, "mysql");
        E2eEnvironment.DeleteDirectory(RunPath);
    }

    /// <summary>用产品自己的客户端执行一条 SQL。</summary>
    /// <param name="sql">SQL 文本。</param>
    /// <returns>调用结果（不校验退出码，由调用方断言）。</returns>
    /// <remarks>
    /// <c>--defaults-extra-file</c> 必须是命令行上的第一个参数，否则 mysql 直接报错退出；
    /// 用它而不是 <c>-p…</c> 是为了不让密码出现在进程列表里。
    /// </remarks>
    public Task<CliResult> SqlAsync(string sql)
        => E2eEnvironment.RunProcessAsync(
            ClientExe, RunPath, TimeSpan.FromMinutes(3),
            // 必须是第一个参数。
            "--defaults-extra-file=" + ClientCnf,
            "-N", "-B", "-e", sql);
}

/// <summary>
/// MySQL 真链路：装真 mysql → 首次启动自动初始化 → 用**产品自己装出来的客户端**执行增删改查。
/// </summary>
/// <remarks>
/// 为什么用 <c>mysql.exe</c> 而不是在测试里引 MySqlConnector：客户端也在被测范围里
/// （它来自同一个包、同一次解压）。用第三方驱动去连，等于跳过了"这个包里的东西能不能用"。
/// <para>
/// 关于密码：首次启动由 <c>--initialize-insecure</c> 建 root 空密码，随后 my.ini 里的
/// init-file 每次启动把密码复位成 <c>root</c>（<c>MysqlConfigBootstrapper.DefaultRootPassword</c>）。
/// 所以下面固定用 root/root，这不是"硬编码的巧合"，而是产品契约。
/// </para>
/// <para>
/// 关于 <c>--defaults-extra-file</c>：它必须是命令行上的<b>第一个</b>参数，否则 mysql 直接报错退出。
/// 用它而不是 <c>-p…</c> 是为了不让密码出现在进程列表里，也避开"命令行里给密码"的告警。
/// </para>
/// </remarks>
public sealed class MySqlE2eTests : IClassFixture<MySqlFixture>
{
    private readonly MySqlFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public MySqlE2eTests(MySqlFixture fixture) => _fixture = fixture;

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

    /// <summary>重启服务后数据仍在（证明写的是数据目录，不是进程内存）。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task DataSurvivesServiceRestart()
    {
        var marker = "marker-" + Guid.NewGuid().ToString("N");

        var prepare = await _fixture.SqlAsync(
            "CREATE DATABASE IF NOT EXISTS e2e_persist; " +
            "CREATE TABLE IF NOT EXISTS e2e_persist.kv (k VARCHAR(20) PRIMARY KEY, v VARCHAR(80)); " +
            "REPLACE INTO e2e_persist.kv (k, v) VALUES ('m', '" + marker + "');").ConfigureAwait(false);
        prepare.EnsureSuccess("写入标记行");

        var beforeRestart = await _fixture.SqlAsync("SELECT v FROM e2e_persist.kv WHERE k = 'm';")
            .ConfigureAwait(false);
        beforeRestart.EnsureSuccess("重启前读回标记");
        beforeRestart.StdOut.Trim().Should().Be(marker);

        var stop = await FlyEnvCli.RunAsync(
            _fixture.RunPath, TimeSpan.FromMinutes(2), "service", "stop", "mysql").ConfigureAwait(false);
        stop.EnsureSuccess("停止 mysql");

        var start = await FlyEnvCli.RunAsync(
            _fixture.RunPath, TimeSpan.FromMinutes(5), "service", "start", "mysql", _fixture.Version)
            .ConfigureAwait(false);
        start.EnsureSuccess("重启 mysql");

        var listening = await E2eEnvironment.WaitForPortAsync(MySqlFixture.Port, TimeSpan.FromMinutes(2))
            .ConfigureAwait(false);
        listening.Should().BeTrue("重启后端口必须重新监听");

        var afterRestart = await _fixture.SqlAsync("SELECT v FROM e2e_persist.kv WHERE k = 'm';")
            .ConfigureAwait(false);
        afterRestart.EnsureSuccess("重启后读回标记");
        afterRestart.StdOut.Trim().Should().Be(
            marker,
            "数据必须落在 datadir 里；重启后丢失说明写的是临时/内存表，或 datadir 每次都被重建");

        await _fixture.SqlAsync("DROP DATABASE e2e_persist;").ConfigureAwait(false);
    }
}
