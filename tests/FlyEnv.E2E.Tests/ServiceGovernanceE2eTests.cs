using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FlyEnv.E2ETests;

/// <summary>
/// 服务治理类别：Consul。
/// </summary>
/// <remarks>
/// 为什么选 Consul 而不是 Nacos：Nacos 在真实源里没有 Windows 构建（<c>pkg fetch nacos</c> 返回 0 个版本），
/// 而且它是 Java 应用，启动慢、依赖 JDK。Consul 是单二进制、<c>agent -dev</c> 就能起，
/// 且自带 KV 存储——这让判据可以落在"写进去再读回来"这种硬事实上。
/// <para>
/// 判据：<c>PUT /v1/kv/...</c> 写一个随机值 → <c>GET</c> 读回 → base64 解码后必须逐字相等。
/// 只断言"8500 有响应"是不够的：Consul 的 UI 在 8500 上，
/// 一个只会返回静态页面的实现同样能通过那种弱判据。
/// </para>
/// </remarks>
public sealed class ConsulFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "consul";

    /// <inheritdoc />
    protected override string SceneName => "governance-consul";

    /// <summary>产品契约里的默认 HTTP 端口。</summary>
    public const int Port = 8500;

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        var probe = await WaitForHttpAsync(LocalUrl(Port, "/v1/status/leader")).ConfigureAwait(false);
        probe.Status.Should().Be(
            200, "Consul 的 /v1/status/leader 必须可读；正文：" + CliResult.Clip(probe.Body, 400));
    }
}

/// <summary>Consul 真链路：选主状态、KV 写入读回。</summary>
public sealed class ServiceGovernanceE2eTests : IClassFixture<ConsulFixture>
{
    private readonly ConsulFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public ServiceGovernanceE2eTests(ConsulFixture fixture) => _fixture = fixture;

    /// <summary>dev 模式下自己必须是 leader：证明集群共识层真的跑起来了。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task DevAgent_BecomesClusterLeader()
    {
        var probe = await E2eEnvironment
            .GetAsync(Url("/v1/status/leader"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(200, CliResult.Clip(probe.Body, 400));

        // 返回形如 "127.0.0.1:8300"。空串表示还没有 leader——那是"进程在但集群没成形"。
        var leader = probe.Body.Trim().Trim('"');
        leader.Should().NotBeNullOrWhiteSpace(
            "没有 leader 说明共识层没成形（进程在、集群不可用）；实际：" + CliResult.Clip(probe.Body, 200));
        leader.Should().Contain(":", "leader 必须是 host:port 形式；实际：" + leader);
    }

    /// <summary>KV 写入后读回：base64 解码必须逐字相等。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task KvPutThenGet_ReturnsExactlyWhatWasWritten()
    {
        var key = "e2e/kv/" + Guid.NewGuid().ToString("N")[..8];
        var value = "value-" + Guid.NewGuid().ToString("N")[..8];

        var put = await E2eEnvironment.SendTextAsync(
            HttpMethod.Put, Url("/v1/kv/" + key), value).ConfigureAwait(false);
        put.Status.Should().Be(200, "KV 写入必须被接受；正文：" + CliResult.Clip(put.Body, 400));
        put.Body.Trim().Should().Be("true", "KV 写入成功时 Consul 返回字面量 true；实际：" + CliResult.Clip(put.Body, 200));

        var get = await E2eEnvironment.GetAsync(Url("/v1/kv/" + key), string.Empty).ConfigureAwait(false);
        get.Status.Should().Be(200, "刚写入的键必须能读到；正文：" + CliResult.Clip(get.Body, 400));

        using var doc = JsonDocument.Parse(get.Body);
        doc.RootElement.ValueKind.Should().Be(JsonValueKind.Array, "Consul 的 KV 读取返回数组");
        var first = doc.RootElement[0];
        first.TryGetProperty("Value", out var encoded).Should().BeTrue("条目里必须带 Value 字段");

        var raw = encoded.GetString();
        raw.Should().NotBeNullOrWhiteSpace("Value 是 base64，不能为空");

        // 逐字相等，而不是"包含"：Consul 存的是原始字节，多一个字符都说明中间有加工。
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(raw!));
        decoded.Should().Be(
            value, "base64 解码后必须与写入的值逐字相等；实际：" + CliResult.Clip(decoded, 200));
    }

    private static string Url(string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{ConsulFixture.Port}{path}");
}
