using System.Globalization;

namespace FlyEnv.E2ETests;

/// <summary>
/// 数据库类别的第二个实现：PostgreSQL（MySQL 已在 <see cref="MySqlE2eTests"/> 覆盖）。
/// </summary>
/// <remarks>
/// 为什么还要 PostgreSQL：它的启动路径和 MySQL 完全不同——
/// 首次启动要先跑 <c>initdb</c> 建集群（<c>PostgresStartPreparer</c> 负责），
/// 常驻进程是 <c>postgres.exe</c> 而不是 <c>pg_ctl.exe</c>（档案里的 <c>startCommand</c> 正是为此）。
/// 这条"两段式启动"只有真跑一次才知道通不通；MySQL 那条链路绿了不代表这条绿。
/// <para>
/// 判据用**产品自己解压出来的 psql**，不用第三方驱动：客户端也在被测范围内，
/// 它来自同一个包、同一次解压。用 Npgsql 去连，等于跳过"这个包里的东西能不能用"。
/// </para>
/// </remarks>
public sealed class PostgresFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "postgresql";

    /// <inheritdoc />
    protected override string SceneName => "db-postgres";

    // 首次 initdb 要建系统表，比普通启动慢得多。
    /// <inheritdoc />
    protected override TimeSpan StartTimeout => TimeSpan.FromMinutes(15);

    /// <summary>产品契约里的默认端口。</summary>
    public const int Port = 5432;

    /// <summary>安装出来的 psql。</summary>
    public string PsqlExe { get; private set; } = string.Empty;

    /// <inheritdoc />
    protected override Task OnInstalledAsync()
    {
        PsqlExe = FindExe("psql.exe");
        File.Exists(PsqlExe).Should().BeTrue($"安装后必须存在 psql.exe：{PsqlExe}");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        await WaitForPortAsync(Port).ConfigureAwait(false);

        // 端口通了不等于能查询（initdb 可能还没收尾）：用一次真实查询确认。
        var ping = await SqlAsync("SELECT 1;").ConfigureAwait(false);
        ping.EnsureSuccess("连接 postgres 并执行 SELECT 1");
        ping.StdOut.Trim().Should().Be("1", "SELECT 1 必须返回 1；返回别的说明连到了另一个实例");
    }

    /// <inheritdoc />
    protected override Task<string?> DiagnoseAsync()
    {
        var log = Path.Combine(ModuleRoot(), "pgsql", "data", "log");
        return Task.FromResult<string?>(Directory.Exists(log)
            ? "PG 日志目录：" + CliResult.Clip(string.Join(", ", Directory.GetFiles(log)), 400)
            : "未找到 PG 日志目录（可能 initdb 就没成功）");
    }

    /// <summary>执行一条 SQL（-tA：只要元组、无对齐，便于逐字断言）。</summary>
    /// <param name="sql">SQL 文本。</param>
    /// <returns>调用结果。</returns>
    /// <remarks>
    /// <c>-w</c> 必须加：initdb 用的是 <c>-A trust</c>，本不该要密码，
    /// 但万一认证配置没生效，psql 会**交互式等待输入**——在 CI 上表现为挂到超时，
    /// 而 <c>-w</c> 让它立刻失败并说明原因。
    /// </remarks>
    public Task<CliResult> SqlAsync(string sql)
        => E2eEnvironment.RunProcessAsync(
            PsqlExe, RunPath, TimeSpan.FromMinutes(3),
            "-h", "127.0.0.1",
            "-p", Port.ToString(CultureInfo.InvariantCulture),
            "-U", "postgres",
            "-d", "postgres",
            "-w", "-tA", "-c", sql);
}

/// <summary>PostgreSQL 真链路：首次初始化 → 能查询 → 建表写入读回。</summary>
public sealed class DatabaseVariantE2eTests : IClassFixture<PostgresFixture>
{
    private const string Table = "e2e_kv";

    private readonly PostgresFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public DatabaseVariantE2eTests(PostgresFixture fixture) => _fixture = fixture;

    /// <summary>建表 → 写入 → 读回 → 更新 → 删除，每步都断言真实行数据。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task CreateInsertSelectUpdateDelete_EachStepVerified()
    {
        await _fixture.SqlAsync($"DROP TABLE IF EXISTS {Table};").ConfigureAwait(false);

        var create = await _fixture.SqlAsync(
            $"CREATE TABLE {Table} (k text PRIMARY KEY, v text NOT NULL);").ConfigureAwait(false);
        create.EnsureSuccess("建表");

        var tables = await _fixture.SqlAsync(
            $"SELECT count(*) FROM information_schema.tables WHERE table_name = '{Table}';").ConfigureAwait(false);
        tables.EnsureSuccess("在系统表里查这张表");
        tables.StdOut.Trim().Should().Be("1", "表必须真的建出来（而不是命令返回 0）");

        var insert = await _fixture.SqlAsync(
            $"INSERT INTO {Table} (k, v) VALUES ('alpha', 'one'), ('beta', 'two');").ConfigureAwait(false);
        insert.EnsureSuccess("插入两行");

        var aggregate = await _fixture.SqlAsync($"SELECT count(*) || ':' || sum(length(v)) FROM {Table};")
            .ConfigureAwait(false);
        aggregate.EnsureSuccess("聚合查询");
        aggregate.StdOut.Trim().Should().Be(
            "2:6", "两行、值的总长度 3+3=6（one/two）；对不上说明写入的不是这两行");

        var update = await _fixture.SqlAsync($"UPDATE {Table} SET v = 'changed' WHERE k = 'alpha';")
            .ConfigureAwait(false);
        update.EnsureSuccess("更新 alpha");

        var updated = await _fixture.SqlAsync($"SELECT v FROM {Table} WHERE k = 'alpha';").ConfigureAwait(false);
        updated.EnsureSuccess("读回更新后的值");
        updated.StdOut.Trim().Should().Be("changed", "改动必须真的写进去了");

        var delete = await _fixture.SqlAsync($"DELETE FROM {Table} WHERE k = 'beta';").ConfigureAwait(false);
        delete.EnsureSuccess("删除 beta");

        var remaining = await _fixture.SqlAsync($"SELECT count(*) FROM {Table};").ConfigureAwait(false);
        remaining.EnsureSuccess("统计剩余行");
        remaining.StdOut.Trim().Should().Be("1", "删掉一行后应只剩 1 行");

        var gone = await _fixture.SqlAsync($"SELECT count(*) FROM {Table} WHERE k = 'beta';").ConfigureAwait(false);
        gone.EnsureSuccess("确认 beta 已不存在");
        gone.StdOut.Trim().Should().Be("0", "被删的行不能再被查到");

        await _fixture.SqlAsync($"DROP TABLE {Table};").ConfigureAwait(false);
    }

    /// <summary>重启服务后数据仍在：证明写的是数据目录，不是进程内存。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task DataSurvivesServiceRestart()
    {
        var marker = "pg-" + Guid.NewGuid().ToString("N");

        var prepare = await _fixture.SqlAsync(
            $"CREATE TABLE IF NOT EXISTS {Table} (k text PRIMARY KEY, v text NOT NULL); " +
            $"INSERT INTO {Table} (k, v) VALUES ('m', '{marker}') ON CONFLICT (k) DO UPDATE SET v = EXCLUDED.v;")
            .ConfigureAwait(false);
        prepare.EnsureSuccess("写入标记行");

        await _fixture.RestartAsync().ConfigureAwait(false);

        var afterRestart = await _fixture.SqlAsync($"SELECT v FROM {Table} WHERE k = 'm';").ConfigureAwait(false);
        afterRestart.EnsureSuccess("重启后读回标记");
        afterRestart.StdOut.Trim().Should().Be(
            marker,
            "数据必须落在数据目录里；重启后丢失说明写的是临时表，或数据目录每次都被重建");

        await _fixture.SqlAsync($"DROP TABLE {Table};").ConfigureAwait(false);
    }
}
