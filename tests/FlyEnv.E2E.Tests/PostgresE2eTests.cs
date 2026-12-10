using System.Net;
using System.Net.Sockets;

namespace FlyEnv.E2ETests;

/// <summary>
/// 数据库类别：PostgreSQL（mysql / qdrant 已在各自文件覆盖）。
/// </summary>
/// <remarks>
/// 这一条**不是**真实全链路，原因不在产品也不在测试：
/// PostgreSQL 明确拒绝以管理员身份运行
/// （<c>Execution of PostgreSQL by a user with administrative permissions is not permitted</c>），
/// 而 GitHub Actions 的 <c>windows-latest</c> runner 就是管理员账户。
/// 与其留一条必然红的用例，不如把它写成**诚实判据**——验的是产品在这条路上有没有做对：
/// <list type="number">
///   <item>安装必须成功（装 ≠ 跑，包本身是好的，binLayout 也要对）；</item>
///   <item>启动必须**如实失败**，而不是假装成功；</item>
///   <item>失败信息必须指出原因是「不能以管理员身份运行」——只说一句「启动失败」
///         等于把用户留在原地，他不知道该换普通账户；</item>
///   <item>失败时不能有进程偷偷占着 5432（假启动比不启动更难排查）。</item>
/// </list>
/// <para>
/// 一旦运行账户不再是管理员（例如换成非提权的 runner），第 2 条会立刻变红——
/// 那正是该把真实全链路（建库 → 建表 → 增删改查 → 重启后仍在）补上的信号。
/// </para>
/// </remarks>
public sealed class PostgresFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "postgresql";

    /// <inheritdoc />
    protected override string SceneName => "db-postgres";

    // 启动由用例自己发起并断言（它**应该**失败，交给基类会在装配阶段就抛）。
    /// <inheritdoc />
    protected override bool StartOnInitialize => false;

    /// <summary>档案里写死的端口。</summary>
    public const int Port = 5432;

    /// <inheritdoc />
    protected override Task OnInstalledAsync()
    {
        // 装成功不等于装对：binLayout 是 {root}/pgsql/bin/pg_ctl.exe，
        // 解压层数变了就会落到别处，而那时「启动失败」会被误读成管理员限制。
        var pgCtl = FindExe("pg_ctl.exe");
        File.Exists(pgCtl).Should().BeTrue($"安装后必须存在 pg_ctl.exe：{pgCtl}");
        return Task.CompletedTask;
    }

    // 没有「就绪」可言：这条链路的前提就是它起不来。
    /// <inheritdoc />
    protected override Task WaitReadyAsync() => Task.CompletedTask;
}

/// <summary>PostgreSQL：管理员账户下的诚实判据（装得上、起不来、说清原因、不留进程）。</summary>
public sealed class PostgresE2eTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public PostgresE2eTests(PostgresFixture fixture) => _fixture = fixture;

    /// <summary>管理员账户下启动必须失败，且失败信息要能指导用户。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task UnderAdministrativeAccount_StartFailsWithAnActionableReason()
    {
        var start = await FlyEnvCli.RunAsync(
            _fixture.RunPath, TimeSpan.FromMinutes(5), "service", "start", "postgresql", _fixture.Version)
            .ConfigureAwait(false);

        start.ExitCode.Should().NotBe(
            0, "管理员账户下 PostgreSQL 拒绝启动，产品必须如实失败而不是假装成功；实际输出：" + Brief(start));

        // 上游二进制的原话是 "…administrative permissions is not permitted."；
        // 产品若已把它本地化，则会出现「管理员」/「权限」。
        // 两类都接受——这条要区分的是「告诉了我为什么」与「只说了启动失败」。
        new[] { "administrative", "管理员", "permission", "权限" }
            .Any(marker => start.All.Contains(marker, StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue(
                "失败信息必须指出原因是「不能以管理员身份运行」，否则用户不知道下一步该做什么；" +
                "实际输出：" + Brief(start));

        (await PortStaysClosedAsync(PostgresFixture.Port, TimeSpan.FromSeconds(3)).ConfigureAwait(false))
            .Should().BeTrue(
                $"启动失败时不能有进程偷偷占用 {PostgresFixture.Port}——" +
                "「报告失败但进程起来了」比干脆失败更难排查");
    }

    // 失败信息里先压掉 \r 刷屏再截断，否则真正的错误会被挤出长度上限。
    private static string Brief(CliResult result) => CliResult.Clip(CliResult.Squeeze(result.All));

    // 在一个窗口内持续确认端口不接受连接：断言「没起来」只能这样证，
    // 一次探测就下结论会在进程来得及 bind 之前通过。
    private static async Task<bool> PortStaysClosedAsync(int port, TimeSpan window)
    {
        var deadline = DateTime.UtcNow + window;
        while (DateTime.UtcNow < deadline)
        {
            if (Accepts(port))
                return false;
            await Task.Delay(200).ConfigureAwait(false);
        }
        return !Accepts(port);
    }

    private static bool Accepts(int port)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
