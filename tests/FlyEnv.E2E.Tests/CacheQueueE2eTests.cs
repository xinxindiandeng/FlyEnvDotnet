using System.Globalization;

namespace FlyEnv.E2ETests;

/// <summary>
/// 缓存与消息队列类别：Redis。
/// </summary>
/// <remarks>
/// 为什么选 Redis 而不是 RabbitMQ：RabbitMQ 在档案里标了 <c>skipSmokeStart</c>
/// （Windows 上 <c>rabbitmq-server.bat</c> 无人值守启动不可靠），拿它当门禁只会得到
/// "红在环境"的噪声。Redis 是单进程、协议简单、启动快，且判据可以做得非常硬。
/// <para>
/// 判据设计：不只看 PING 回 PONG（那只证明"端口在听且会读一行"），
/// 而是要求**状态在服务端累积**——<c>INCR</c> 连做两次必须得到 1 和 2。
/// 一个只会回固定字符串的假实现过不了这一条。
/// </para>
/// </remarks>
public sealed class RedisFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "redis";

    /// <inheritdoc />
    protected override string SceneName => "cache-redis";

    /// <summary>产品契约里的默认端口。</summary>
    public const int Port = 6379;

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        await WaitForPortAsync(Port).ConfigureAwait(false);

        // 端口通了不等于协议层就绪：用一条最便宜的命令确认。
        var pong = await RedisLite.CommandAsync(Port, "PING").ConfigureAwait(false);
        pong.Should().Be("PONG", "PING 必须回 +PONG；回别的说明连到的不是 redis");
    }
}

/// <summary>Redis 真链路：协议应答、键值往返、服务端状态累积。</summary>
public sealed class CacheQueueE2eTests : IClassFixture<RedisFixture>
{
    private readonly RedisFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public CacheQueueE2eTests(RedisFixture fixture) => _fixture = fixture;

    /// <summary>SET → GET 往返：写进去的必须原样读回来。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task RoundTripsKeyValue()
    {
        var key = "e2e:kv:" + Guid.NewGuid().ToString("N")[..8];
        var value = "v-" + Guid.NewGuid().ToString("N")[..8];

        var set = await RedisLite.CommandAsync(RedisFixture.Port, "SET", key, value).ConfigureAwait(false);
        set.Should().Be("OK", "SET 必须回 +OK；实际：" + CliResult.Clip(set, 200));

        var got = await RedisLite.CommandAsync(RedisFixture.Port, "GET", key).ConfigureAwait(false);
        got.Should().Be(value, "GET 必须原样返回刚写入的值");

        var missing = await RedisLite.CommandAsync(RedisFixture.Port, "GET", key + ":absent").ConfigureAwait(false);
        missing.Should().BeEmpty("不存在的键必须返回空批量串（nil），而不是报错或返回别的键");
    }

    /// <summary>INCR 连做两次得 1、2：证明状态真的在服务端累积。</summary>
    /// <returns>异步任务。</returns>
    /// <remarks>
    /// 这条是针对"假实现"的：只回 PONG / 只存最后一行的实现会两次都返回同一个值。
    /// 计数器是唯一一个**不需要读回**就能证明累积语义的操作。
    /// </remarks>
    [E2eFact]
    public async Task IncrementsCounter_ProvingServerSideState()
    {
        var key = "e2e:counter:" + Guid.NewGuid().ToString("N")[..8];

        var first = await RedisLite.CommandAsync(RedisFixture.Port, "INCR", key).ConfigureAwait(false);
        first.Should().Be("1", "首次 INCR 必须得 1；实际：" + CliResult.Clip(first, 200));

        var second = await RedisLite.CommandAsync(RedisFixture.Port, "INCR", key).ConfigureAwait(false);
        second.Should().Be(
            "2", "第二次 INCR 必须得 2 —— 仍为 1 说明状态没在服务端累积，前面那条 SET/GET 也就不足为凭");

        var type = await RedisLite.CommandAsync(RedisFixture.Port, "TYPE", key).ConfigureAwait(false);
        type.Should().Be("string", "INCR 建出来的键类型是 string（redis 的计数器就是字符串）");
    }

    /// <summary>重启后键仍在：证明持久化真的落盘（不是纯内存模式）。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task KeySurvivesServiceRestart()
    {
        var key = "e2e:persist:" + Guid.NewGuid().ToString("N")[..8];
        var value = "p-" + Guid.NewGuid().ToString("N")[..8];

        var set = await RedisLite.CommandAsync(RedisFixture.Port, "SET", key, value).ConfigureAwait(false);
        set.Should().Be("OK", CliResult.Clip(set, 200));

        // SAVE 是同步落盘：不显式落盘时 RDB 只在满足 save 条件或退出时写，
        // 而"优雅停止是否触发落盘"本身不该是这条用例要赌的东西。
        var save = await RedisLite.CommandAsync(RedisFixture.Port, "SAVE").ConfigureAwait(false);
        save.Should().Be("OK", "SAVE 必须成功；失败说明进程没有写数据目录的权限：" + CliResult.Clip(save, 300));

        await _fixture.RestartAsync().ConfigureAwait(false);

        var got = await RedisLite.CommandAsync(RedisFixture.Port, "GET", key).ConfigureAwait(false);
        got.Should().Be(
            value,
            "重启后键必须还在 —— 丢失说明 RDB 落到了临时目录，或每次启动都重建数据目录");
    }
}
