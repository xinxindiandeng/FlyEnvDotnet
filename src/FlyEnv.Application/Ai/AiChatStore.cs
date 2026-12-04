using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlyEnv.Application.Ai;

/// <summary>AI 对话文档加载结果（fail-closed：坏文件返回空文档 + 原因，不阻塞启动）。</summary>
public sealed record AiChatLoadResult
{
    /// <summary>文档（文件缺失/损坏时为空文档，服务地址取默认）。</summary>
    public AiChatDocument Document { get; init; } = new();

    /// <summary>文件是否存在。</summary>
    public bool FileExists { get; init; }

    /// <summary>IO/解析失败原因（空=正常；文件缺失也算正常）。</summary>
    public string Error { get; init; } = string.Empty;
}

/// <summary>
/// AI 对话持久化（<c>ai-chats.json</c>）：加载/保存 + 归一化（数量上限、地址规范化）。
/// 写入先落 <c>.tmp</c> 再原子替换，避免半截文件；旧文件保留 <c>.bak</c>。
/// </summary>
public static class AiChatStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// 读取文档（文件缺失=空文档且不算错误；损坏=空文档 + <see cref="AiChatLoadResult.Error"/>）。
    /// </summary>
    /// <param name="path">文件全路径。</param>
    /// <returns>加载结果（已归一化）。</returns>
    public static AiChatLoadResult Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new AiChatLoadResult { FileExists = false };

        try
        {
            using var stream = File.OpenRead(path);
            var document = JsonSerializer.Deserialize<AiChatDocument>(stream, Options) ?? new AiChatDocument();
            return new AiChatLoadResult { Document = Normalize(document), FileExists = true };
        }
        catch (JsonException ex)
        {
            return new AiChatLoadResult { FileExists = true, Error = "invalid json: " + ex.Message };
        }
        catch (IOException ex)
        {
            return new AiChatLoadResult { FileExists = true, Error = "io error: " + ex.Message };
        }
        catch (UnauthorizedAccessException ex)
        {
            return new AiChatLoadResult { FileExists = true, Error = "access denied: " + ex.Message };
        }
    }

    /// <summary>
    /// 写入文档（目录不存在则创建；先写 <c>.tmp</c> 再原子替换，旧文件备份为 <c>.bak</c>）。
    /// </summary>
    /// <param name="path">文件全路径。</param>
    /// <param name="document">文档（内部先归一化再落盘）。</param>
    public static void Save(string path, AiChatDocument document)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var normalized = Normalize(document);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
            JsonSerializer.Serialize(stream, normalized, Options);

        if (File.Exists(path))
        {
            var backup = path + ".bak";
            try
            {
                File.Copy(path, backup, overwrite: true);
            }
            catch (IOException)
            {
                // 备份失败不影响主流程（如被占用）；主文件替换仍会执行。
            }
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// 归一化：地址规范化（补协议/去尾斜杠）、会话按更新时间倒序、数量上限裁剪、空标识补 GUID。
    /// 纯函数（不触 IO），可直接单测。
    /// </summary>
    /// <param name="document">原始文档（不会被修改）。</param>
    /// <returns>归一化后的新文档。</returns>
    public static AiChatDocument Normalize(AiChatDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var sessions = (document.Sessions ?? [])
            .Where(s => s is not null)
            .Select(s =>
            {
                if (string.IsNullOrWhiteSpace(s.Id))
                    s.Id = Guid.NewGuid().ToString("n");
                s.Title = string.IsNullOrWhiteSpace(s.Title) ? FirstLine(s) : s.Title.Trim();
                s.Prompt ??= string.Empty;
                s.Messages = (s.Messages ?? []).Where(m => m is not null).ToList();
                if (s.Messages.Count > AiChatDefaults.MaxMessagesPerSession)
                    s.Messages.RemoveRange(0, s.Messages.Count - AiChatDefaults.MaxMessagesPerSession);
                return s;
            })
            .OrderByDescending(s => s.UpdatedAt)
            .Take(AiChatDefaults.MaxSessions)
            .ToList();

        var prompts = (document.Prompts ?? [])
            .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name))
            .GroupBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        return new AiChatDocument
        {
            Version = document.Version <= 0 ? 1 : document.Version,
            ServerUrl = NormalizeUrl(document.ServerUrl),
            Model = (document.Model ?? string.Empty).Trim(),
            Sessions = sessions,
            Prompts = prompts,
        };
    }

    /// <summary>地址规范化：空白回默认；无协议补 <c>http://</c>；去掉尾部斜杠。</summary>
    /// <param name="url">原始地址。</param>
    /// <returns>可拼接 <c>/api/chat</c> 的基地址。</returns>
    public static string NormalizeUrl(string? url)
    {
        var text = (url ?? string.Empty).Trim();
        if (text.Length == 0)
            return AiChatDefaults.ServerUrl;
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "http://" + text;
        return text.TrimEnd('/');
    }

    // 标题兜底：首条用户消息的第一行（截断 24 字）。
    private static string FirstLine(AiChatSession session)
    {
        var text = session.Messages.FirstOrDefault(m => m.Role == "user")?.Content ?? string.Empty;
        var line = text.Split('\n', 2)[0].Trim();
        if (line.Length == 0)
            return "New chat";
        return line.Length <= 24 ? line : line[..24];
    }
}
