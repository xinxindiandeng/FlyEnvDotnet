using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using FlyEnv.Application.Ai;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// Ollama 客户端：模型列表解析、流式 NDJSON 增量、错误传播（HTTP 非 2xx / error 字段）。
/// 用桩 HttpMessageHandler 驱动，不触网。
/// </summary>
public class OllamaClientTests
{
    [Fact(DisplayName = "模型列表：解析 name 并按名称排序")]
    public async Task ListModels_parses_and_sorts()
    {
        const string body = """
            {"models":[{"name":"qwen2.5:7b"},{"name":"llama3.1:8b"},{"name":"codellama:7b"}]}
            """;
        var client = new OllamaClient(new HttpClient(new StubHandler(HttpStatusCode.OK, body)));

        var models = await client.ListModelsAsync("127.0.0.1:11434", CancellationToken.None);

        models.Should().Equal("codellama:7b", "llama3.1:8b", "qwen2.5:7b");
    }

    [Fact(DisplayName = "模型列表：服务端无 models 字段时返回空集")]
    public async Task ListModels_tolerates_missing_models()
    {
        var client = new OllamaClient(new HttpClient(new StubHandler(HttpStatusCode.OK, "{}")));

        var models = await client.ListModelsAsync("http://host", CancellationToken.None);

        models.Should().BeEmpty();
    }

    [Fact(DisplayName = "模型列表：HTTP 非 2xx 抛 OllamaException 并带状态码")]
    public async Task ListModels_throws_on_http_error()
    {
        var client = new OllamaClient(new HttpClient(new StubHandler(HttpStatusCode.NotFound, "not found")));

        var act = () => client.ListModelsAsync("http://host", CancellationToken.None);

        var ex = await act.Should().ThrowAsync<OllamaException>();
        ex.Which.StatusCode.Should().Be(404);
        ex.Which.Message.Should().Contain("404");
    }

    [Fact(DisplayName = "模型列表：响应不是合法 JSON 抛 OllamaException")]
    public async Task ListModels_throws_on_invalid_json()
    {
        var client = new OllamaClient(new HttpClient(new StubHandler(HttpStatusCode.OK, "<html>")));

        var act = () => client.ListModelsAsync("http://host", CancellationToken.None);

        (await act.Should().ThrowAsync<OllamaException>()).Which.Message.Should().Contain("invalid json");
    }

    [Fact(DisplayName = "流式对话：逐行产出增量文本，done=true 即结束")]
    public async Task ChatStream_yields_deltas_until_done()
    {
        const string body = """
            {"message":{"role":"assistant","content":"Hel"},"done":false}
            {"message":{"role":"assistant","content":"lo"},"done":false}

            {"message":{"role":"assistant","content":"!"},"done":true}
            """;
        var handler = new StubHandler(HttpStatusCode.OK, body);
        var client = new OllamaClient(new HttpClient(handler));

        var chunks = new List<string>();
        await foreach (var chunk in client.ChatStreamAsync(
                           "http://host", "m", [new AiChatMessage { Role = "user", Content = "hi" }],
                           null, 0.7, CancellationToken.None))
        {
            chunks.Add(chunk);
        }

        chunks.Should().Equal("Hel", "lo", "!");
    }

    [Fact(DisplayName = "流式对话：请求体带 system 提示词并跳过失败消息")]
    public async Task ChatStream_builds_request_body()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"done":true}""");
        var client = new OllamaClient(new HttpClient(handler));
        var messages = new List<AiChatMessage>
        {
            new() { Role = "user", Content = "q1" },
            new() { Role = "assistant", Content = "boom", Error = "timeout" },
            new() { Role = "user", Content = "q2" },
        };

        await foreach (var _ in client.ChatStreamAsync(
                           "http://host", "qwen", messages, "你是助手", 0.3, CancellationToken.None))
        {
            // 消费完流
        }

        using var body = JsonDocument.Parse(handler.LastBody!);
        body.RootElement.GetProperty("model").GetString().Should().Be("qwen");
        body.RootElement.GetProperty("stream").GetBoolean().Should().BeTrue();
        body.RootElement.GetProperty("options").GetProperty("temperature").GetDouble().Should().Be(0.3);

        var sent = body.RootElement.GetProperty("messages").EnumerateArray().ToList();
        sent.Should().HaveCount(3, "system + 两条有效消息（失败消息被跳过）");
        sent[0].GetProperty("role").GetString().Should().Be("system");
        sent[0].GetProperty("content").GetString().Should().Be("你是助手");
        sent.Select(m => m.GetProperty("content").GetString()).Should().Equal("你是助手", "q1", "q2");
    }

    [Fact(DisplayName = "流式对话：服务端 error 字段抛 OllamaException")]
    public async Task ChatStream_throws_on_error_field()
    {
        var client = new OllamaClient(
            new HttpClient(new StubHandler(HttpStatusCode.OK, """{"error":"model not found"}""")));

        var act = async () =>
        {
            await foreach (var _ in client.ChatStreamAsync(
                               "http://host", "m", [new AiChatMessage { Role = "user", Content = "hi" }],
                               null, 0.7, CancellationToken.None))
            {
            }
        };

        (await act.Should().ThrowAsync<OllamaException>()).Which.Message.Should().Be("model not found");
    }

    [Fact(DisplayName = "流式对话：HTTP 非 2xx 抛 OllamaException")]
    public async Task ChatStream_throws_on_http_error()
    {
        var client = new OllamaClient(new HttpClient(new StubHandler(HttpStatusCode.InternalServerError, "boom")));

        var act = async () =>
        {
            await foreach (var _ in client.ChatStreamAsync(
                               "http://host", "m", [new AiChatMessage { Role = "user", Content = "hi" }],
                               null, 0.7, CancellationToken.None))
            {
            }
        };

        (await act.Should().ThrowAsync<OllamaException>()).Which.StatusCode.Should().Be(500);
    }

    [Fact(DisplayName = "流式对话：非 JSON 行（心跳）被忽略，不打断流")]
    public async Task ChatStream_ignores_non_json_lines()
    {
        const string body = """
            ping
            {"message":{"content":"ok"},"done":false}
            {"done":true}
            """;
        var client = new OllamaClient(new HttpClient(new StubHandler(HttpStatusCode.OK, body)));

        var chunks = new List<string>();
        await foreach (var chunk in client.ChatStreamAsync(
                           "http://host", "m", [new AiChatMessage { Role = "user", Content = "hi" }],
                           null, 0.7, CancellationToken.None))
        {
            chunks.Add(chunk);
        }

        chunks.Should().Equal("ok");
    }

    [Fact(DisplayName = "模型名缺失时参数校验抛 ArgumentException")]
    public async Task ChatStream_requires_model()
    {
        var client = new OllamaClient(new HttpClient(new StubHandler(HttpStatusCode.OK, "")));

        var act = async () =>
        {
            await foreach (var _ in client.ChatStreamAsync(
                               "http://host", " ", [new AiChatMessage { Role = "user", Content = "hi" }],
                               null, 0.7, CancellationToken.None))
            {
            }
        };

        await act.Should().ThrowAsync<ArgumentException>();
    }

    // 桩 handler：固定状态码 + 正文，记录最后一次请求体（断言请求构造）。
    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
                LastBody = await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/x-ndjson"),
            };
        }
    }
}
