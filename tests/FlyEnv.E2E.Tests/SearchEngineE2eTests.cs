using System.Globalization;
using System.Text.Json;

namespace FlyEnv.E2ETests;

/// <summary>
/// 搜索引擎类别：MeiliSearch。
/// </summary>
/// <remarks>
/// 为什么选 MeiliSearch 而不是 Elasticsearch：ES 的档案里 <c>startupGraceSeconds=180</c>，
/// 在 CI 上单是"等它 bind"就要三分钟，还不算 JVM 冷启动的抖动；
/// 而且它需要一份能起单节点的配置。MeiliSearch 是单二进制、裸跑即用，
/// 索引与搜索都是同步语义清晰的 REST。
/// <para>
/// 判据：建索引 → 写入一条带随机 token 的文档 → 用 token 搜索必须命中，
/// 再用一个不可能存在的词搜索必须为空。第二条同样重要：
/// 只断言"能搜到"的话，一个把任何查询都返回全部文档的实现也能通过。
/// </para>
/// </remarks>
public sealed class MeiliFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "meilisearch";

    /// <inheritdoc />
    protected override string SceneName => "search-meili";

    /// <summary>产品契约里的默认端口。</summary>
    public const int Port = 7700;

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        var probe = await WaitForHttpAsync(LocalUrl(Port, "/health")).ConfigureAwait(false);
        probe.Status.Should().Be(
            200, "MeiliSearch 的 /health 必须返回 200；正文：" + CliResult.Clip(probe.Body, 400));
    }

    /// <inheritdoc />
    protected override Task OnInstalledAsync()
    {
        // 遥测会向外网发请求：CI 上外网抖动时它会卡在启动阶段，表现为"进程在、端口不监听"。
        // 这是测试环境该关掉的东西，不是产品行为。
        Environment.SetEnvironmentVariable("MEILI_NO_ANALYTICS", "true");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override Task<string?> DiagnoseAsync()
    {
        // "进程活着但端口不监听"是最难猜的一类：把数据目录与一级项打出来，
        // 至少能区分"卡在初始化"与"根本没解析到正确的可执行文件"。
        var root = ModuleRoot();
        var layout = Directory.Exists(root)
            ? string.Join(", ", Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName))
            : "(安装目录不存在)";
        var db = Path.Combine(root, "data.ms");
        return Task.FromResult<string?>(
            $"安装目录一级项：{CliResult.Clip(layout, 500)}；data.ms 存在={Directory.Exists(db)}");
    }
}

/// <summary>MeiliSearch 真链路：索引 → 写入 → 命中 → 空查询为空。</summary>
public sealed class SearchEngineE2eTests : IClassFixture<MeiliFixture>
{
    private const string Index = "e2e_products";

    private readonly MeiliFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public SearchEngineE2eTests(MeiliFixture fixture) => _fixture = fixture;

    /// <summary>写入的文档必须能被按词命中，且不相关的词搜不到。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task IndexedDocument_IsFoundByKeyword_AndAbsentForUnknownWord()
    {
        var token = "tok" + Guid.NewGuid().ToString("N")[..8];
        var absent = "absent" + Guid.NewGuid().ToString("N")[..8];

        // 1) 建索引 + 写文档。MeiliSearch 会自动推断主键 id。
        var add = await E2eEnvironment.SendJsonAsync(
            HttpMethod.Post,
            Url($"/indexes/{Index}/documents"),
            $$"""[{"id":1,"name":"{{token}}","note":"indexed by e2e"}]""").ConfigureAwait(false);

        add.Status.Should().BeOneOf(
            [200, 202],
            "写入文档必须被接受（200/202）；正文：" + CliResult.Clip(add.Body, 600));

        // 2) 写入是异步任务：必须等到 succeeded，否则紧接着的搜索会因索引未就绪而空。
        await WaitTaskAsync(add.Body).ConfigureAwait(false);

        // 3) 按 token 搜索必须命中。
        var hit = await E2eEnvironment
            .GetAsync(Url($"/indexes/{Index}/search?q={token}"), string.Empty).ConfigureAwait(false);
        hit.Status.Should().Be(200, CliResult.Clip(hit.Body, 600));

        using (var doc = JsonDocument.Parse(hit.Body))
        {
            var hits = doc.RootElement.GetProperty("hits");
            hits.GetArrayLength().Should().BeGreaterThan(
                0, $"写入的文档必须能被它自己的 token 搜到；实际响应：" + CliResult.Clip(hit.Body, 800));

            var first = hits[0];
            first.GetProperty("name").GetString().Should().Be(
                token, "命中的必须是我们写入的那条文档");
        }

        // 4) 不存在的词必须搜不到：排除"任何查询都返回全部文档"的假实现。
        var empty = await E2eEnvironment
            .GetAsync(Url($"/indexes/{Index}/search?q={absent}"), string.Empty).ConfigureAwait(false);
        empty.Status.Should().Be(200, CliResult.Clip(empty.Body, 400));

        using (var doc = JsonDocument.Parse(empty.Body))
        {
            doc.RootElement.GetProperty("hits").GetArrayLength().Should().Be(
                0, "不可能存在的词必须得到空结果；有命中说明搜索没在按词匹配");
        }
    }

    // 轮询 /tasks/{uid} 直到 succeeded 或超时。失败时把任务详情原样带出去。
    private async Task WaitTaskAsync(string addResponseBody)
    {
        using var addDoc = JsonDocument.Parse(addResponseBody);
        addDoc.RootElement.TryGetProperty("taskUid", out var uid).Should().BeTrue(
            "写入响应必须带 taskUid；实际：" + CliResult.Clip(addResponseBody, 400));

        var taskId = uid.GetInt64().ToString(CultureInfo.InvariantCulture);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        string last = string.Empty;

        while (DateTime.UtcNow < deadline)
        {
            var probe = await E2eEnvironment
                .GetAsync(Url("/tasks/" + taskId), string.Empty).ConfigureAwait(false);
            last = probe.Body;

            using var doc = JsonDocument.Parse(probe.Body);
            if (doc.RootElement.TryGetProperty("status", out var status))
            {
                var value = status.GetString();
                if (string.Equals(value, "succeeded", StringComparison.Ordinal))
                    return;

                if (string.Equals(value, "failed", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"MeiliSearch 索引任务失败（task {taskId}）：" + CliResult.Clip(probe.Body, 800));
                }
            }

            await Task.Delay(500).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"MeiliSearch 索引任务 {taskId} 在 60s 内没有完成；最后响应：" + CliResult.Clip(last, 800));
    }

    private static string Url(string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{MeiliFixture.Port}{path}");
}
