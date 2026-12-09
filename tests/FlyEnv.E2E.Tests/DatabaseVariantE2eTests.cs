using System.Globalization;
using System.Text.Json;

namespace FlyEnv.E2ETests;

/// <summary>
/// 数据库类别的第二个实现：Qdrant（MySQL 已在 <see cref="MySqlE2eTests"/> 覆盖）。
/// </summary>
/// <remarks>
/// 为什么不是 PostgreSQL：PG 明确拒绝以管理员身份启动
/// （"Execution of PostgreSQL by a user with administrative permissions is not permitted"），
/// 而 GitHub Actions 的 windows-latest runner 就是管理员账户 —— 这条链路在 CI 上**永远**跑不了。
/// 与其留一个必然红的用例，不如换一个能在同一台机器上真正服务的数据库。
/// <para>
/// 为什么选 Qdrant：它是向量库，判据是"写入向量 → 按相似度检索 → 命中自己"，
/// 与 MySQL 的"关系型 CRUD"互补，而不是把同一件事再做一遍。它只暴露 HTTP，不需要额外客户端。
/// </para>
/// <para>
/// 判据分三步，缺一不可：① 建 collection；② 写入一个带 payload 的点；
/// ③ 用同一个向量检索，必须命中 id=1 **且** payload 里的随机串对得上
/// —— 只断言"有命中"的话，一个返回固定结果的实现也能过。
/// </para>
/// </remarks>
public sealed class QdrantFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "qdrant";

    /// <inheritdoc />
    protected override string SceneName => "db-qdrant";

    /// <summary>产品契约里的 REST 端口（6334 是 gRPC，不用）。</summary>
    public const int Port = 6333;

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        var probe = await WaitForHttpAsync(LocalUrl(Port, "/collections")).ConfigureAwait(false);
        probe.Status.Should().Be(
            200, "Qdrant 的 /collections 必须可读；正文：" + CliResult.Clip(probe.Body, 400));
    }

    /// <inheritdoc />
    protected override Task<string?> DiagnoseAsync()
    {
        var root = ModuleRoot();
        var storage = Path.Combine(root, "storage");
        return Task.FromResult<string?>(
            $"storage 存在={Directory.Exists(storage)}；安装目录一级项：" +
            CliResult.Clip(Directory.Exists(root)
                ? string.Join(", ", Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName))
                : "(不存在)", 400));
    }
}

/// <summary>Qdrant 真链路：建集合 → 写点 → 按向量检索命中 → 不存在的集合 404。</summary>
public sealed class DatabaseVariantE2eTests : IClassFixture<QdrantFixture>
{
    private const string Collection = "e2e_vectors";

    private readonly QdrantFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public DatabaseVariantE2eTests(QdrantFixture fixture) => _fixture = fixture;

    /// <summary>写入的向量必须能被自己检索到，且 payload 逐字一致。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task UpsertedVector_IsFoundBySimilaritySearch()
    {
        var marker = "qdrant-" + Guid.NewGuid().ToString("N")[..8];

        // 先删再建：重复运行（或上一次中断）留下的集合会让 PUT 返回 400。
        await E2eEnvironment.SendJsonAsync(
            HttpMethod.Delete, Url($"/collections/{Collection}"), "{}").ConfigureAwait(false);

        var create = await E2eEnvironment.SendJsonAsync(
            HttpMethod.Put, Url($"/collections/{Collection}"),
            """{"vectors":{"size":4,"distance":"Dot"}}""").ConfigureAwait(false);
        create.Status.Should().Be(200, "建集合必须成功；正文：" + CliResult.Clip(create.Body, 600));

        // 定界符用三级 `$`：payload 结尾是 `"}}]}`，插值一结束就紧跟两个连续右大括号，
        // 而 `$$` 前缀的插值定界符正好是 `}}` —— 编译器分不清"插值结束"与"内容里的 `}}`"（CS9007）。
        var upsert = await E2eEnvironment.SendJsonAsync(
            HttpMethod.Put, Url($"/collections/{Collection}/points?wait=true"),
            $$$"""{"points":[{"id":1,"vector":[0.05,0.61,0.76,0.74],"payload":{"marker":"{{{marker}}}"}}]}""")
            .ConfigureAwait(false);
        upsert.Status.Should().Be(200, "写入点必须成功；正文：" + CliResult.Clip(upsert.Body, 600));

        // 用 `/points/query` 而不是 `/points/search`：后者从 1.10 起就是 deprecated，
        // 而版本取的是"源里最新"（会一直往前走）。写在新端点上，用例才不会被上游删旧端点搞红。
        var search = await E2eEnvironment.SendJsonAsync(
            HttpMethod.Post, Url($"/collections/{Collection}/points/query"),
            """{"query":[0.05,0.61,0.76,0.74],"limit":1,"with_payload":true}""").ConfigureAwait(false);
        search.Status.Should().Be(200, "检索必须成功；正文：" + CliResult.Clip(search.Body, 600));

        using var doc = JsonDocument.Parse(search.Body);
        var hits = doc.RootElement.GetProperty("result").GetProperty("points");
        hits.GetArrayLength().Should().BeGreaterThan(
            0, "刚写入的向量必须能被它自己检索到；实际：" + CliResult.Clip(search.Body, 800));

        var top = hits[0];
        top.GetProperty("id").GetInt64().Should().Be(1, "命中的必须是我们写入的那个点");
        top.GetProperty("payload").GetProperty("marker").GetString().Should().Be(
            marker, "payload 必须原样返回 —— 对不上说明命中的是别的数据");
    }

    /// <summary>不存在的集合必须 404：证明请求真的进了集合路由，而不是被通用兜底。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task UnknownCollection_Returns404()
    {
        var absent = "absent_" + Guid.NewGuid().ToString("N")[..8];
        var probe = await E2eEnvironment
            .GetAsync(Url($"/collections/{absent}"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(
            404, "不存在的集合必须返回 404；返回 200 说明请求被通用兜底吞掉了；正文：" +
            CliResult.Clip(probe.Body, 600));
    }

    private static string Url(string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{QdrantFixture.Port}{path}");
}
