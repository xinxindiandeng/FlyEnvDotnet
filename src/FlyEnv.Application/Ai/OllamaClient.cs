using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace FlyEnv.Application.Ai;

/// <summary>Ollama 调用失败（HTTP 非 2xx 或服务端返回 <c>error</c> 字段）。</summary>
public sealed class OllamaException : Exception
{
    /// <summary>构造异常。</summary>
    /// <param name="message">错误信息。</param>
    /// <param name="statusCode">HTTP 状态码（0=非 HTTP 错误，如服务端 error 字段）。</param>
    public OllamaException(string message, int statusCode = 0) : base(message) => StatusCode = statusCode;

    /// <summary>HTTP 状态码（0 表示非状态码类错误）。</summary>
    public int StatusCode { get; }
}

/// <summary>
/// Ollama HTTP 客户端（对齐 demo <c>AIOllama</c>：<c>/api/chat</c> 流式 NDJSON + <c>/api/tags</c> 模型列表）。
/// 只用 BCL（HttpClient + JsonDocument），无反射序列化，AOT 安全。
/// 注意：流式对话可能持续数分钟，注入的 <see cref="HttpClient"/> 应把 <c>Timeout</c> 设为
/// <see cref="Timeout.InfiniteTimeSpan"/>（超时由调用方的 CancellationToken 控制）。
/// </summary>
public sealed class OllamaClient
{
    private readonly HttpClient _http;

    /// <summary>构造客户端。</summary>
    /// <param name="http">共享 HttpClient（长生命周期）。</param>
    public OllamaClient(HttpClient http)
        => _http = http ?? throw new ArgumentNullException(nameof(http));

    /// <summary>拉取已安装模型名（GET <c>/api/tags</c>，按名称排序）。</summary>
    /// <param name="baseUrl">服务基地址（如 <c>http://127.0.0.1:11434</c>）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>模型名列表（服务端无模型时为空）。</returns>
    /// <exception cref="OllamaException">HTTP 失败或响应不是合法 JSON。</exception>
    public async Task<IReadOnlyList<string>> ListModelsAsync(string baseUrl, CancellationToken ct)
    {
        var url = AiChatStore.NormalizeUrl(baseUrl) + "/api/tags";
        string body;
        int status;
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            status = (int)response.StatusCode;
            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new OllamaException(ex.Message);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OllamaException("请求超时：" + ex.Message);
        }

        if (status is < 200 or > 299)
            throw new OllamaException($"HTTP {status}: {Trim(body)}", status);

        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("models", out var models)
                || models.ValueKind != JsonValueKind.Array)
                return [];

            var names = new List<string>();
            foreach (var model in models.EnumerateArray())
            {
                if (model.TryGetProperty("name", out var name)
                    && name.GetString() is { Length: > 0 } text)
                    names.Add(text);
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }
        catch (JsonException ex)
        {
            throw new OllamaException("invalid json: " + ex.Message, status);
        }
    }

    /// <summary>
    /// 流式对话（POST <c>/api/chat</c>，<c>stream:true</c>）：逐块产出增量文本。
    /// 调用方按块追加到 UI；枚举结束即本轮完成，异常时抛出 <see cref="OllamaException"/>。
    /// </summary>
    /// <param name="baseUrl">服务基地址。</param>
    /// <param name="model">模型名（空=抛 <see cref="ArgumentException"/>）。</param>
    /// <param name="messages">上下文消息（按时间正序；system 由 <paramref name="systemPrompt"/> 提供）。</param>
    /// <param name="systemPrompt">系统提示词（空=不发送 system 消息）。</param>
    /// <param name="temperature">采样温度。</param>
    /// <param name="ct">取消令牌（取消即停止生成）。</param>
    /// <returns>增量文本块序列。</returns>
    public async IAsyncEnumerable<string> ChatStreamAsync(
        string baseUrl,
        string model,
        IReadOnlyList<AiChatMessage> messages,
        string? systemPrompt,
        double temperature,
        [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(messages);

        var url = AiChatStore.NormalizeUrl(baseUrl) + "/api/chat";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(BuildRequestBody(model, messages, systemPrompt, temperature)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        HttpResponseMessage response;
        try
        {
            response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new OllamaException(ex.Message);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OllamaException("请求超时：" + ex.Message);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                throw new OllamaException($"HTTP {(int)response.StatusCode}: {Trim(errorBody)}",
                    (int)response.StatusCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            while (true)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    yield break; // 流结束（正常收尾）

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var (delta, done, error) = ParseChunk(line);
                if (error is not null)
                    throw new OllamaException(error);

                if (delta.Length > 0)
                    yield return delta;

                if (done)
                    yield break;
            }
        }
    }

    // 请求体（手写 JSON，避免反射序列化；AOT 安全）。
    private static byte[] BuildRequestBody(
        string model, IReadOnlyList<AiChatMessage> messages, string? systemPrompt, double temperature)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("model", model);
            writer.WriteBoolean("stream", true);
            writer.WriteStartArray("messages");

            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                writer.WriteStartObject();
                writer.WriteString("role", "system");
                writer.WriteString("content", systemPrompt);
                writer.WriteEndObject();
            }

            foreach (var message in messages)
            {
                // 失败消息不进上下文（对齐 demo：error 项被过滤）。
                if (message.Error is not null)
                    continue;

                writer.WriteStartObject();
                writer.WriteString("role", message.Role);
                writer.WriteString("content", message.Content);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartObject("options");
            writer.WriteNumber("temperature", temperature);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    // 单行 NDJSON 解析：{"message":{"content":"..."},"done":false} / {"error":"..."}。
    private static (string Delta, bool Done, string? Error) ParseChunk(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            if (root.TryGetProperty("error", out var error)
                && error.GetString() is { Length: > 0 } errorText)
                return (string.Empty, true, errorText);

            var delta = string.Empty;
            if (root.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.Object)
            {
                if (message.TryGetProperty("content", out var content)
                    && content.GetString() is { Length: > 0 } text)
                    delta = text;
                // 推理模型（thinking）在正文为空时也要有可见输出，避免界面长时间空白。
                else if (message.TryGetProperty("thinking", out var thinking)
                         && thinking.GetString() is { Length: > 0 } reasoning)
                    delta = reasoning;
            }

            var done = root.TryGetProperty("done", out var doneElement)
                && doneElement.ValueKind == JsonValueKind.True;
            return (delta, done, null);
        }
        catch (JsonException)
        {
            // 非 JSON 行（如代理注入的心跳）：忽略，不打断流。
            return (string.Empty, false, null);
        }
    }

    // 错误正文截断（避免把整页 HTML 塞进 UI）。
    private static string Trim(string text)
    {
        var single = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= 300 ? single : single[..300] + "…";
    }
}
