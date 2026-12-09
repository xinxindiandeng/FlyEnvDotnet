using System.Globalization;
using System.Text.Json;

namespace FlyEnv.E2ETests;

/// <summary>
/// 邮件服务器类别：Mailpit。
/// </summary>
/// <remarks>
/// 判据必须分两段，缺一不可：
/// ① SMTP 会话走到 <c>250</c>（服务端收下了 DATA）；
/// ② 管理 API <c>/api/v1/messages</c> 里能查到这封信的主题。
/// <para>
/// 只看 ① 是不够的：一个在 DATA 阶段读完正文就回 250、然后什么都不存的实现同样能过。
/// 只看 ② 也不行：那可能是别人投的信。主题用随机串，让两段指向同一封信。
/// </para>
/// </remarks>
public sealed class MailpitFixture : ServiceSceneFixture
{
    /// <inheritdoc />
    protected override string Module => "mailpit";

    /// <inheritdoc />
    protected override string SceneName => "mail-mailpit";

    /// <summary>SMTP 端口。</summary>
    public const int SmtpPort = 1025;

    /// <summary>HTTP 管理端口。</summary>
    public const int HttpPort = 8025;

    /// <inheritdoc />
    protected override async Task WaitReadyAsync()
    {
        // 先等 SMTP：HTTP 起来了但 SMTP 还没 bind 的窗口是存在的（两个监听器分别初始化）。
        await WaitForPortAsync(SmtpPort).ConfigureAwait(false);
        var probe = await WaitForHttpAsync(LocalUrl(HttpPort, "/api/v1/messages")).ConfigureAwait(false);
        probe.Status.Should().Be(
            200, "Mailpit 的管理 API 必须可读；正文：" + CliResult.Clip(probe.Body, 400));
    }
}

/// <summary>Mailpit 真链路：SMTP 投递 → 管理 API 查得到 → 正文可取回。</summary>
public sealed class MailServerE2eTests : IClassFixture<MailpitFixture>
{
    private readonly MailpitFixture _fixture;

    /// <summary>注入共享装配。</summary>
    /// <param name="fixture">共享装配。</param>
    public MailServerE2eTests(MailpitFixture fixture) => _fixture = fixture;

    /// <summary>投一封信，然后在 API 里按主题找到它。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task DeliveredMessage_IsVisibleThroughApi()
    {
        var subject = "e2e-subject-" + Guid.NewGuid().ToString("N")[..8];
        var body = "body-" + Guid.NewGuid().ToString("N")[..8];

        await SmtpLite.SendAsync(
            MailpitFixture.SmtpPort, "sender@e2e.local", "rcpt@e2e.local", subject, body).ConfigureAwait(false);

        var probe = await E2eEnvironment
            .GetAsync(Url("/api/v1/messages"), string.Empty).ConfigureAwait(false);
        probe.Status.Should().Be(200, CliResult.Clip(probe.Body, 400));

        using var doc = JsonDocument.Parse(probe.Body);
        doc.RootElement.TryGetProperty("messages", out var messages).Should().BeTrue(
            "管理 API 必须返回 messages 数组；实际：" + CliResult.Clip(probe.Body, 400));

        var found = messages.EnumerateArray()
            .Any(m => m.TryGetProperty("Subject", out var s) && s.GetString() == subject);
        found.Should().BeTrue(
            $"刚投递的邮件（主题 {subject}）必须出现在列表里 —— " +
            "SMTP 回了 250 却查不到，说明服务端没有真的把它存下来；实际：" +
            CliResult.Clip(probe.Body, 800));
    }

    /// <summary>按 ID 取回正文：证明存的不只是头部摘要。</summary>
    /// <returns>异步任务。</returns>
    [E2eFact]
    public async Task MessageBody_CanBeFetchedById()
    {
        var subject = "e2e-body-" + Guid.NewGuid().ToString("N")[..8];
        var body = "unique-body-" + Guid.NewGuid().ToString("N")[..8];

        await SmtpLite.SendAsync(
            MailpitFixture.SmtpPort, "sender@e2e.local", "rcpt@e2e.local", subject, body).ConfigureAwait(false);

        var list = await E2eEnvironment.GetAsync(Url("/api/v1/messages"), string.Empty).ConfigureAwait(false);
        list.Status.Should().Be(200, CliResult.Clip(list.Body, 400));

        using var doc = JsonDocument.Parse(list.Body);
        var target = doc.RootElement.GetProperty("messages").EnumerateArray()
            .FirstOrDefault(m => m.TryGetProperty("Subject", out var s) && s.GetString() == subject);
        target.ValueKind.Should().NotBe(
            JsonValueKind.Undefined, "先决条件：刚投递的那封信必须在列表里（上一条用例覆盖这一点）");

        target.TryGetProperty("ID", out var id).Should().BeTrue("列表条目必须带 ID，否则无法取正文");
        var messageId = id.GetString()!;

        var detail = await E2eEnvironment
            .GetAsync(Url("/api/v1/message/" + messageId), string.Empty).ConfigureAwait(false);
        detail.Status.Should().Be(200, "按 ID 取信必须成功；正文：" + CliResult.Clip(detail.Body, 400));
        detail.Body.Should().Contain(
            body, "取回的正文里必须包含我们投递的那段随机串 —— 不包含说明只存了头部");
    }

    private static string Url(string path)
        => string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{MailpitFixture.HttpPort}{path}");
}
