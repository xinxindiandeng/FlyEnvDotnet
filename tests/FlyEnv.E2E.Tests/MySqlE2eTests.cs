using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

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
public sealed class MySqlE2eTests : IAsyncLifetime
{
    private const int DbPort = 3306;

    private string _runPath = string.Empty;
    private string _version = string.Empty;
    private string _clientExe = string.Empty;
    private string _clientCnf = string.Empty;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (!E2eGate.Enabled)
            return;

        _runPath = E2eEnvironment.CreateRunPath("mysql");
        var versions = await FlyEnvCli.FetchVersionsAsync(_runPath, "mysql").ConfigureAwait(false);
        _version = FlyEnvCli.PickLatest(versions);
        await FlyEnvCli.InstallAsync(_runPath, "mysql", _version).ConfigureAwait(false);

        _clientExe = E2eEnvironment.FindModuleExecutable(_runPath, "mysql", "mysql.exe");

        _clientCnf = Path.Combine(_runPath, "client.cnf");
        await File.WriteAllTextAsync(
            _clientCnf,
            $"[client]{Environment.NewLine}user=root{Environment.NewLine}password=root{Environment.NewLine}" +
            $"host=127.0.0.1{Environment.NewLine}port={DbPort.ToString(CultureInfo.InvariantCulture)}{Environment.NewLine}" +
            $"default-character-set=utf8mb4{Environment.NewLine}",
            new UTF8Encoding(false)).ConfigureAwait(false);

        // 首次启动要跑 --initialize（建系统表），比普通启动慢得多，超时给足。
        var start = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(15), "service", "start", "mysql", _version).ConfigureAwait(false);
        start.EnsureSuccess($"启动 mysql {_version}");

        var listening = await E2eEnvironment.WaitForPortAsync(DbPort, TimeSpan.FromMinutes(3)).ConfigureAwait(false);
        listening.Should().BeTrue(
            $"mysql 必须监听 {DbPort.ToString(CultureInfo.InvariantCulture)}。启动输出：" + CliResult.Clip(start.All));

        // 端口通了不等于能认证（初始化可能没完成）：用一次真实查询确认服务就绪。
        var ping = await SqlAsync("SELECT 1;").ConfigureAwait(false);
        ping.EnsureSuccess("连接 mysql 并执行 SELECT 1");
        ping.StdOut.Trim().Should().Be("1", "SELECT 1 必须返回 1；返回其它说明连到了别的实例");
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (!E2eGate.Enabled || string.IsNullOrEmpty(_runPath))
            return;
        await FlyEnvCli.RunAsync(_runPath, TimeSpan.FromMinutes(2), "service", "stop", "mysql").ConfigureAwait(false);
        E2eEnvironment.CollectEvidence(_runPath, "mysql");
        E2eEnvironment.DeleteDirectory(_runPath);
    }

    /// <summary>建库建表 → 插入 → 查询 → 更新 → 删除 → 复查，每步都断言真实行数据。</summary>
    [E2eFact]
    public async Task CreateInsertSelectUpdateDelete_EachStepVerified()
    {
        await SqlAsync("DROP DATABASE IF EXISTS e2e_crud;").ConfigureAwait(false);

        var create = await SqlAsync(
            "CREATE DATABASE e2e_crud CHARACTER SET utf8mb4; " +
            "CREATE TABLE e2e_crud.items (id INT PRIMARY KEY AUTO_INCREMENT, name VARCHAR(50) NOT NULL, qty INT NOT NULL);")
            .ConfigureAwait(false);
        create.EnsureSuccess("建库建表");

        var tables = await SqlAsync("SHOW TABLES FROM e2e_crud;").ConfigureAwait(false);
        tables.EnsureSuccess("列出表");
        tables.StdOut.Should().Contain("items", "表必须真的建出来（而不是只返回 0）");

        var insert = await SqlAsync(
            "INSERT INTO e2e_crud.items (name, qty) VALUES ('alpha', 1), ('beta', 2);").ConfigureAwait(false);
        insert.EnsureSuccess("插入两行");

        var aggregate = await SqlAsync("SELECT COUNT(*), SUM(qty) FROM e2e_crud.items;").ConfigureAwait(false);
        aggregate.EnsureSuccess("聚合查询");
        aggregate.StdOut.Trim().Should().Be("2\t3", "两行、数量合计 3（tab 分隔，-N -B 的固定格式）");

        var update = await SqlAsync("UPDATE e2e_crud.items SET qty = qty + 40 WHERE name = 'alpha';").ConfigureAwait(false);
        update.EnsureSuccess("更新 alpha 的数量");

        var updated = await SqlAsync("SELECT qty FROM e2e_crud.items WHERE name = 'alpha';").ConfigureAwait(false);
        updated.EnsureSuccess("读回更新后的值");
        updated.StdOut.Trim().Should().Be("41", "1 + 40 = 41，改动必须真的写进去了");

        var delete = await SqlAsync("DELETE FROM e2e_crud.items WHERE name = 'beta';").ConfigureAwait(false);
        delete.EnsureSuccess("删除 beta");

        var remaining = await SqlAsync("SELECT COUNT(*) FROM e2e_crud.items;").ConfigureAwait(false);
        remaining.EnsureSuccess("统计剩余行");
        remaining.StdOut.Trim().Should().Be("1", "删掉一行后应只剩 1 行");

        var gone = await SqlAsync("SELECT COUNT(*) FROM e2e_crud.items WHERE name = 'beta';").ConfigureAwait(false);
        gone.EnsureSuccess("确认 beta 已不存在");
        gone.StdOut.Trim().Should().Be("0", "被删的行不能再被查到");

        var drop = await SqlAsync("DROP DATABASE e2e_crud;").ConfigureAwait(false);
        drop.EnsureSuccess("删除测试库");

        var afterDrop = await SqlAsync("SHOW DATABASES LIKE 'e2e_crud';").ConfigureAwait(false);
        afterDrop.EnsureSuccess("确认库已删除");
        afterDrop.StdOut.Trim().Should().BeEmpty("库删掉后不该还能列出来");
    }

    /// <summary>重启服务后数据仍在（证明写的是数据目录，不是进程内存）。</summary>
    [E2eFact]
    public async Task DataSurvivesServiceRestart()
    {
        var marker = "marker-" + Guid.NewGuid().ToString("N");

        var prepare = await SqlAsync(
            "CREATE DATABASE IF NOT EXISTS e2e_persist; " +
            "CREATE TABLE IF NOT EXISTS e2e_persist.kv (k VARCHAR(20) PRIMARY KEY, v VARCHAR(80)); " +
            "REPLACE INTO e2e_persist.kv (k, v) VALUES ('m', '" + marker + "');").ConfigureAwait(false);
        prepare.EnsureSuccess("写入标记行");

        var beforeRestart = await SqlAsync("SELECT v FROM e2e_persist.kv WHERE k = 'm';").ConfigureAwait(false);
        beforeRestart.EnsureSuccess("重启前读回标记");
        beforeRestart.StdOut.Trim().Should().Be(marker);

        var stop = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(2), "service", "stop", "mysql").ConfigureAwait(false);
        stop.EnsureSuccess("停止 mysql");

        var start = await FlyEnvCli.RunAsync(
            _runPath, TimeSpan.FromMinutes(5), "service", "start", "mysql", _version).ConfigureAwait(false);
        start.EnsureSuccess("重启 mysql");

        var listening = await E2eEnvironment.WaitForPortAsync(DbPort, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        listening.Should().BeTrue("重启后端口必须重新监听");

        var afterRestart = await SqlAsync("SELECT v FROM e2e_persist.kv WHERE k = 'm';").ConfigureAwait(false);
        afterRestart.EnsureSuccess("重启后读回标记");
        afterRestart.StdOut.Trim().Should().Be(
            marker,
            "数据必须落在 datadir 里；重启后丢失说明写的是临时/内存表，或 datadir 每次都被重建");

        await SqlAsync("DROP DATABASE e2e_persist;").ConfigureAwait(false);
    }

    private Task<CliResult> SqlAsync(string sql)
        => E2eEnvironment.RunProcessAsync(
            _clientExe, _runPath, TimeSpan.FromMinutes(3),
            // 必须是第一个参数，见类注释。
            "--defaults-extra-file=" + _clientCnf,
            "-N", "-B", "-e", sql);
}
