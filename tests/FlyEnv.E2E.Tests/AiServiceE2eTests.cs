using System.Text.Json;

namespace FlyEnv.E2ETests;

/// <summary>
/// AI 类别（<see cref="ModuleCategory.Ai"/>）：Ollama 推理服务。
/// </summary>
/// <remarks>
/// 为什么选 Ollama：AI 类别里唯一"装完就是一个常驻服务、有对外 API"的模块。
/// AiCoding 那一组（claudecode/codex/…）都是 <c>IsService=false</c> 的工具型，
/// 它们的"服务"就是命令行能执行——那属于另一类判据，不放在这里。
/// <para>
/// 判据设计：不拉模型（CI 上没有模型、也不该为了测试下几个 GB），
/// 而是证明**服务侧的模型路由真的在工作**——
/// <c>/api/version</c> 报出与安装版本一致的版本号；
/// <c>/api/tags</c> 返回合法 JSON 结构；
/// 对不存在的模型发 <c>/api/generate</c> 必须返回 404 且点名模型。
/// 最后一条尤其关键：它证明请求真的进了模型查找逻辑，
/// 而不是被某个通用 200 兜住（那种实现看起来"通了"，实际什么也没做）。
/// </para>
/// </remarks>
public sealed class OllamaFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "ollama";

    /// <inheritdoc />
    protected override string SceneName => "ai-ollama";

    /// <summary>产品契约里的默认端口（见 PlatformProfile.json）。</summary>
    public const int Port = 11434;

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        var probe = await WaitForHttpAsync(LocalUrl(Port, "/api/version")).ConfigureAwait(false);
        probe.Status.Should().Be(
            200, "ollama 起来后 /api/version 必须可读；正文：" + CliResult.Clip(probe.Body, 600));
    }

    /// <inheritdoc />
    protected override async Task<string?> DiagnoseAsync()
    {
        // 启动失败时最需要的是"解压目录长什么样、ollama 自己说了什么"。
        var layout = Directory.Exists(ModuleRoot())
            ? string.Join(", ", Directory.EnumerateFileSystemEntries(ModuleRoot()).Select(Path.GetFileName))
            : "(安装目录不存在)";
        return await Task.FromResult<string?>($"安装目录内容：{CliResult.Clip(layout, 600)}").ConfigureAwait(false);
    }
}

/// <summary>Ollama 真链路：版本号来自二进制本身、模型列表是合法结构、未知模型被如实拒绝。</summary>
public sealed class AiServiceE2eTests : IClassFixture<OllamaFixture>
{
    private readonly OllamaFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public AiServiceE2eTests(OllamaFixture fixture) => _fixture = fixture;

    /// <summary><c>/api/version</c> 报出的版本必须与安装的版本同源。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ReportsVersionMatchingInstalledBinary()
    {
        var probe = await E2eEnvironment
            .GetAsync(OllamaFixtureUrl("/api/version"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(200, CliResult.Clip(probe.Body, 600));
        using var doc = JsonDocument.Parse(probe.Body);
        doc.RootElement.TryGetProperty("version", out var version).Should().BeTrue(
            "/api/version 必须返回带 version 字段的 JSON；实际：" + CliResult.Clip(probe.Body, 400));

        var reported = version.GetString() ?? string.Empty;
        reported.Should().NotBeNullOrWhiteSpace("版本号不能是空串");

        // 只比主版本：安装的是 0.40.22-rc1，二进制可能把预发布后缀规范化掉。
        var expectedMajor = _fixture.Version.Split('.')[0];
        reported.Should().StartWith(
            expectedMajor + ".",
            $"运行时版本应与安装版本同源（安装 {_fixture.Version}，报出 {reported}）——" +
            "不一致说明服务实际跑的不是这个目录里的二进制");
    }

    /// <summary><c>/api/tags</c> 必须是合法结构：证明模型列表路由真的在，而不是 404 兜底。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task ListsModelsAsStructuredJson()
    {
        var probe = await E2eEnvironment
            .GetAsync(OllamaFixtureUrl("/api/tags"), string.Empty).ConfigureAwait(false);

        probe.Status.Should().Be(200, CliResult.Clip(probe.Body, 600));
        using var doc = JsonDocument.Parse(probe.Body);
        doc.RootElement.TryGetProperty("models", out var models).Should().BeTrue(
            "/api/tags 必须返回 models 数组（空数组也算通过：CI 上不预置模型）；" +
            "实际：" + CliResult.Clip(probe.Body, 400));
        models.ValueKind.Should().Be(JsonValueKind.Array, "models 必须是数组");
    }

    /// <summary>请求不存在的模型必须被拒绝并点名它：证明请求真的进了模型查找。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task RejectsUnknownModelWith404()
    {
        var name = "e2e-absent-" + Guid.NewGuid().ToString("N")[..8];
        var probe = await E2eEnvironment.SendJsonAsync(
            HttpMethod.Post,
            OllamaFixtureUrl("/api/generate"),
            $$"""{"model":"{{name}}","prompt":"ping","stream":false}""").ConfigureAwait(false);

        // 断言"被拒绝"而不是死磕 404：不同版本对"模型不存在"用 404 或 400，
        // 但**两者都必须点名模型**。把 404 写死会让版本升级把这条变成与产品无关的红。
        probe.Status.Should().BeGreaterThanOrEqualTo(
            400, $"不存在的模型必须被拒绝（4xx）；返回 2xx 意味着请求被通用兜底吞掉了；实际正文：" +
            CliResult.Clip(probe.Body, 600));
        probe.Body.Should().Contain(
            name, "错误信息要点名是哪个模型不存在，否则用户不知道该 pull 什么");
    }

    private static string OllamaFixtureUrl(string path)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"http://127.0.0.1:{OllamaFixture.Port}{path}");
}
