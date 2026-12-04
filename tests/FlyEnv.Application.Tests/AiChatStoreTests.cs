using System.IO;
using System.Text.Json;
using FluentAssertions;
using FlyEnv.Application.Ai;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// AI 对话持久化（ai-chats.json）：归一化规则、往返、缺失/损坏 fail-closed、原子写。
/// </summary>
public class AiChatStoreTests : IDisposable
{
    [Fact(DisplayName = "归一化：空地址回默认、无协议补 http、去尾斜杠")]
    public void Normalize_fixes_server_url()
    {
        AiChatStore.NormalizeUrl(null).Should().Be(AiChatDefaults.ServerUrl);
        AiChatStore.NormalizeUrl("  ").Should().Be(AiChatDefaults.ServerUrl);
        AiChatStore.NormalizeUrl("127.0.0.1:11434").Should().Be("http://127.0.0.1:11434");
        AiChatStore.NormalizeUrl("http://host:1234/").Should().Be("http://host:1234");
        AiChatStore.NormalizeUrl("https://host/ollama//").Should().Be("https://host/ollama");
    }

    [Fact(DisplayName = "归一化：会话按更新时间倒序并按上限裁剪、空标识补 GUID")]
    public void Normalize_sorts_and_caps_sessions()
    {
        var document = new AiChatDocument
        {
            Sessions = Enumerable.Range(0, AiChatDefaults.MaxSessions + 5)
                .Select(i => new AiChatSession
                {
                    Id = string.Empty,
                    Title = $"s{i}",
                    UpdatedAt = DateTimeOffset.Now.AddMinutes(-i),
                })
                .ToList(),
        };

        var normalized = AiChatStore.Normalize(document);

        normalized.Sessions.Should().HaveCount(AiChatDefaults.MaxSessions);
        normalized.Sessions[0].Title.Should().Be("s0", "最新的会话排在最前");
        normalized.Sessions.Should().OnlyContain(s => s.Id.Length > 0);
    }

    [Fact(DisplayName = "归一化：单会话消息超上限时保留最近的")]
    public void Normalize_trims_messages_keeping_latest()
    {
        var session = new AiChatSession
        {
            Id = "s",
            Title = "t",
            Messages = Enumerable.Range(0, AiChatDefaults.MaxMessagesPerSession + 10)
                .Select(i => new AiChatMessage { Role = "user", Content = $"m{i}" })
                .ToList(),
        };

        var normalized = AiChatStore.Normalize(new AiChatDocument { Sessions = [session] });

        var messages = normalized.Sessions[0].Messages;
        messages.Should().HaveCount(AiChatDefaults.MaxMessagesPerSession);
        messages[^1].Content.Should().Be($"m{AiChatDefaults.MaxMessagesPerSession + 9}", "保留最新消息");
        messages[0].Content.Should().Be("m10", "最旧的 10 条被裁剪");
    }

    [Fact(DisplayName = "归一化：标题为空时取首条用户消息首行（截断 24 字）")]
    public void Normalize_derives_title_from_first_user_message()
    {
        var document = new AiChatDocument
        {
            Sessions =
            [
                new AiChatSession
                {
                    Id = "a",
                    Title = string.Empty,
                    Messages =
                    [
                        new AiChatMessage { Role = "system", Content = "sys" },
                        new AiChatMessage { Role = "user", Content = "请帮我排查 Nginx 启动失败\n第二行" },
                    ],
                },
                new AiChatSession { Id = "b", Title = "  ", Messages = [] },
            ],
        };

        var normalized = AiChatStore.Normalize(document);

        normalized.Sessions.Should().Contain(s => s.Id == "a" && s.Title == "请帮我排查 Nginx 启动失败");
        normalized.Sessions.Should().Contain(s => s.Id == "b" && s.Title == "New chat");
    }

    [Fact(DisplayName = "归一化：自定义提示词按名称去重（忽略大小写）")]
    public void Normalize_dedupes_prompts_by_name()
    {
        var document = new AiChatDocument
        {
            Prompts =
            [
                new AiPrompt { Id = "1", Name = "诊断", Content = "a" },
                new AiPrompt { Id = "2", Name = "诊断", Content = "b" },
                new AiPrompt { Id = "3", Name = " ", Content = "c" },
            ],
        };

        var normalized = AiChatStore.Normalize(document);

        normalized.Prompts.Should().HaveCount(1);
        normalized.Prompts[0].Content.Should().Be("a", "同名保留先出现的");
    }

    [Fact(DisplayName = "加载：文件缺失返回空文档且不算错误")]
    public void Load_missing_file_returns_empty_document()
    {
        var result = AiChatStore.Load(TempPath());

        result.FileExists.Should().BeFalse();
        result.Error.Should().BeEmpty();
        result.Document.ServerUrl.Should().Be(AiChatDefaults.ServerUrl);
        result.Document.Sessions.Should().BeEmpty();
    }

    [Fact(DisplayName = "加载：损坏 JSON 返回空文档 + 原因（不抛）")]
    public void Load_corrupt_file_fails_closed()
    {
        var path = TempPath();
        File.WriteAllText(path, "{ not json");

        var result = AiChatStore.Load(path);

        result.FileExists.Should().BeTrue();
        result.Error.Should().Contain("invalid json");
        result.Document.Sessions.Should().BeEmpty();
    }

    [Fact(DisplayName = "保存后加载：会话/消息/提示词/地址完整往返")]
    public void SaveThenLoad_round_trips_document()
    {
        var path = TempPath();
        var document = new AiChatDocument
        {
            ServerUrl = "http://127.0.0.1:11434",
            Model = "qwen2.5:7b",
            Sessions =
            [
                new AiChatSession
                {
                    Id = "s1",
                    Title = "诊断 Nginx",
                    Prompt = "你是运维助手",
                    UpdatedAt = DateTimeOffset.Now,
                    Messages =
                    [
                        new AiChatMessage { Role = "user", Content = "为什么 502" },
                        new AiChatMessage { Role = "assistant", Content = "upstream 未启动", Model = "qwen2.5:7b" },
                    ],
                },
            ],
            Prompts = [new AiPrompt { Id = "p1", Name = "自定义", Content = "prompt" }],
        };

        AiChatStore.Save(path, document);
        var result = AiChatStore.Load(path);

        result.Error.Should().BeEmpty();
        result.Document.Model.Should().Be("qwen2.5:7b");
        result.Document.Sessions.Should().ContainSingle();
        result.Document.Sessions[0].Messages.Should().HaveCount(2);
        result.Document.Sessions[0].Messages[1].Content.Should().Be("upstream 未启动");
        result.Document.Sessions[0].Messages[1].Model.Should().Be("qwen2.5:7b");
        result.Document.Prompts.Should().ContainSingle(p => p.Name == "自定义");
    }

    [Fact(DisplayName = "保存：不留下 .tmp 且第二次保存生成 .bak 备份")]
    public void Save_is_atomic_and_keeps_backup()
    {
        var path = TempPath();

        AiChatStore.Save(path, new AiChatDocument { Model = "m1" });
        File.Exists(path + ".tmp").Should().BeFalse("临时文件必须被原子替换掉");

        AiChatStore.Save(path, new AiChatDocument { Model = "m2" });

        File.Exists(path + ".bak").Should().BeTrue("第二次保存前应备份旧文件");
        AiChatStore.Load(path).Document.Model.Should().Be("m2");
    }

    [Fact(DisplayName = "保存：坏会话不阻断写入（归一化后落盘）")]
    public void Save_normalizes_before_write()
    {
        var path = TempPath();
        var document = new AiChatDocument
        {
            ServerUrl = "  127.0.0.1:11434/ ",
            Sessions = [new AiChatSession { Id = "", Title = "", Messages = [] }],
        };

        AiChatStore.Save(path, document);
        var text = File.ReadAllText(path);
        using var parsed = JsonDocument.Parse(text);

        parsed.RootElement.GetProperty("serverUrl").GetString().Should().Be("http://127.0.0.1:11434");
        parsed.RootElement.GetProperty("sessions")[0].GetProperty("id").GetString().Should().NotBeNullOrEmpty();
    }

    private string TempPath()
    {
        var path = Path.Combine(Path.GetTempPath(), "flyenv-ai-" + Guid.NewGuid().ToString("n") + ".json");
        _files.Add(path);
        return path;
    }

    // 本用例建的临时 JSON 文件：进 IDisposable 统一删。
    // 注意要连 .bak / .tmp 一起删 —— Save 会原子替换并备份旧文件，
    // 只删主文件仍会留两个伴生文件（2026-12-03 实测清出 152 个 .json + 302 个 .bak）。
    private readonly List<string> _files = new();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var path in _files)
        {
            foreach (var suffix in new[] { string.Empty, ".bak", ".tmp" })
            {
                try
                {
                    if (File.Exists(path + suffix))
                        File.Delete(path + suffix);
                }
                catch (IOException)
                {
                    // 句柄晚释放：残留无害，不掩盖断言失败。
                }
                catch (UnauthorizedAccessException)
                {
                    // 同上。
                }
            }
        }
        _files.Clear();
    }
}
