using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using FlyEnv.Application.Ai;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// AI 助手页 VM：加载/会话切换/流式发送/提示词模板/模型拉取/删除，全走内存文件 + 桩 Ollama。
/// 断言重点是「流式增量真的进了消息」「失败不进上下文」「落盘内容与会话一致」。
/// </summary>
public sealed class AiChatViewModelTests
{
    private const string Path = "/mem/ai-chats.json";

    // ---- 内存文件替身 ----

    private sealed class MemoryFiles
    {
        public readonly Dictionary<string, string> Files = new();

        public Task<string> Read(string path, CancellationToken ct)
            => Task.FromResult(Files.TryGetValue(path, out var text) ? text : "{}");

        public Task Write(string path, string text, CancellationToken ct)
        {
            Files[path] = text;
            return Task.CompletedTask;
        }
    }

    // 桩 Ollama：按路径返回固定 NDJSON / tags 响应，记录请求体。
    private sealed class StubHandler : HttpMessageHandler
    {
        public string Tags { get; set; } = """{"models":[{"name":"qwen2.5:7b"},{"name":"llama3.1:8b"}]}""";
        public string[] ChatLines { get; set; } = ["""{"message":{"content":"你好"},"done":true}"""];
        public string? LastChatBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/api/tags", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Tags, Encoding.UTF8) };

            LastChatBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(string.Join("\n", ChatLines), Encoding.UTF8),
            };
        }
    }

    private static (AiChatViewModel Vm, MemoryFiles Files, StubHandler Handler) Build(string? seed = null)
    {
        var files = new MemoryFiles();
        if (seed is not null)
            files.Files[Path] = seed;

        var handler = new StubHandler();
        var vm = new AiChatViewModel(Path, files.Read, files.Write, new OllamaClient(new HttpClient(handler)));
        return (vm, files, handler);
    }

    private static AiChatDocument ReadSaved(MemoryFiles files)
        => JsonSerializer.Deserialize<AiChatDocument>(
            files.Files[Path],
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    [Fact(DisplayName = "构造：文件缺失时自动建立一个空会话（可直接输入）")]
    public async Task Ctor_creates_empty_session_when_file_missing()
    {
        var (vm, _, _) = Build();
        await vm.Ready;

        vm.Sessions.Should().ContainSingle();
        vm.CurrentSession.Should().NotBeNull();
        vm.CurrentSession!.Title.Should().Be("新会话");
        vm.Messages.Should().BeEmpty();
        vm.HasMessages.Should().BeFalse();
    }

    [Fact(DisplayName = "构造：加载已有文档 → 地址/模型/会话/消息/提示词全还原")]
    public async Task Ctor_restores_document()
    {
        const string seed = """
            {
              "version": 1,
              "serverUrl": "http://127.0.0.1:11434",
              "model": "qwen2.5:7b",
              "sessions": [
                {
                  "id": "s1",
                  "title": "诊断",
                  "prompt": "你是助手",
                  "updatedAt": "2026-12-01T00:00:00+08:00",
                  "messages": [
                    { "role": "user", "content": "为什么 502" },
                    { "role": "assistant", "content": "upstream 未启动" }
                  ]
                }
              ],
              "prompts": [ { "id": "p1", "name": "自定义", "content": "prompt" } ]
            }
            """;
        var (vm, _, _) = Build(seed);
        await vm.Ready;

        vm.ServerUrl.Should().Be("http://127.0.0.1:11434");
        vm.Model.Should().Be("qwen2.5:7b");
        vm.Models.Should().Contain("qwen2.5:7b");
        vm.Sessions.Should().ContainSingle();
        vm.Messages.Should().HaveCount(2);
        vm.Messages[0].IsUser.Should().BeTrue();
        vm.Messages[1].Display.Should().Be("upstream 未启动");
        vm.Prompts.Should().Contain(p => p.Name == "自定义");
        vm.Prompts.Should().Contain(p => p.Name == "环境诊断", "内置模板始终可用");
    }

    [Fact(DisplayName = "新建会话：插入列表首位并切换，落盘包含两个会话")]
    public async Task NewSession_inserts_and_persists()
    {
        var (vm, files, _) = Build();
        await vm.Ready;

        vm.NewSessionCommand.Execute(null);

        vm.Sessions.Should().HaveCount(2);
        vm.CurrentSession.Should().BeSameAs(vm.Sessions[0]);
        await vm.SaveAsync();
        ReadSaved(files).Sessions.Should().HaveCount(2);
    }

    [Fact(DisplayName = "发送：用户消息 + 助手流式增量追加，标题取首条用户消息，落盘一致")]
    public async Task Send_streams_assistant_reply()
    {
        var (vm, files, handler) = Build();
        await vm.Ready;
        vm.Model = "qwen2.5:7b";
        handler.ChatLines =
        [
            """{"message":{"content":"Hel"},"done":false}""",
            """{"message":{"content":"lo"},"done":true}""",
        ];

        vm.Input = "帮我看看 nginx";
        await vm.SendCommand.ExecuteAsync(null);

        vm.Messages.Should().HaveCount(2);
        vm.Messages[0].IsUser.Should().BeTrue();
        vm.Messages[0].Content.Should().Be("帮我看看 nginx");
        vm.Messages[1].IsAssistant.Should().BeTrue();
        vm.Messages[1].Content.Should().Be("Hello", "两段增量应拼接");
        vm.CurrentSession!.Title.Should().Be("帮我看看 nginx");
        vm.Input.Should().BeEmpty("发送后清空输入框");
        vm.IsBusy.Should().BeFalse();

        var saved = ReadSaved(files);
        saved.Sessions[0].Messages.Should().HaveCount(2);
        saved.Sessions[0].Messages[1].Content.Should().Be("Hello");
        saved.Model.Should().Be("qwen2.5:7b");
    }

    [Fact(DisplayName = "发送：失败消息标记错误、不参与后续上下文、状态行给出原因")]
    public async Task Send_records_error_and_excludes_failed_message()
    {
        var (vm, _, handler) = Build();
        await vm.Ready;
        vm.Model = "m";
        handler.ChatLines = ["""{"error":"model not found"}"""];

        vm.Input = "q1";
        await vm.SendCommand.ExecuteAsync(null);

        vm.Messages.Should().HaveCount(2);
        vm.Messages[1].HasError.Should().BeTrue();
        vm.Messages[1].Display.Should().Contain("model not found");
        vm.Status.Should().Contain("发送失败");

        // 第二轮：失败消息不应出现在请求体里。
        handler.ChatLines = ["""{"message":{"content":"ok"},"done":true}"""];
        vm.Input = "q2";
        await vm.SendCommand.ExecuteAsync(null);

        using var body = JsonDocument.Parse(handler.LastChatBody!);
        var sent = body.RootElement.GetProperty("messages").EnumerateArray()
            .Select(m => m.GetProperty("content").GetString()).ToList();
        sent.Should().NotContain("model not found", "失败消息被过滤");
        sent.Should().Equal("q1", "q2"); // 失败轮的空助手消息不进上下文
    }

    [Fact(DisplayName = "发送：未选模型时拒绝并提示（不发起请求）")]
    public async Task Send_requires_model()
    {
        var (vm, _, handler) = Build();
        await vm.Ready;
        vm.Model = string.Empty;

        vm.Input = "hi";
        await vm.SendCommand.ExecuteAsync(null);

        vm.Messages.Should().BeEmpty();
        vm.Status.Should().Contain("请先选择模型");
        handler.LastChatBody.Should().BeNull();
    }

    [Fact(DisplayName = "发送：空输入时命令不可执行")]
    public async Task Send_disabled_for_blank_input()
    {
        var (vm, _, _) = Build();
        await vm.Ready;

        vm.Input = "   ";
        vm.SendCommand.CanExecute(null).Should().BeFalse();

        vm.Input = "hi";
        vm.SendCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact(DisplayName = "刷新模型：填充列表并自动选中第一个，落盘记录")]
    public async Task RefreshModels_populates_and_selects()
    {
        var (vm, files, _) = Build();
        await vm.Ready;

        await vm.RefreshModelsCommand.ExecuteAsync(null);

        vm.Models.Should().Equal("llama3.1:8b", "qwen2.5:7b");
        vm.Model.Should().Be("llama3.1:8b");
        vm.Status.Should().Contain("2");
        ReadSaved(files).Model.Should().Be("llama3.1:8b");
    }

    [Fact(DisplayName = "刷新模型：连接失败只更新状态行（不抛）")]
    public async Task RefreshModels_reports_connection_failure()
    {
        var (vm, _, handler) = Build();
        await vm.Ready;
        handler.Tags = "oops";

        await vm.RefreshModelsCommand.ExecuteAsync(null);

        vm.Status.Should().Contain("连接失败");
        vm.Models.Should().BeEmpty();
    }

    [Fact(DisplayName = "提示词：应用内置模板 → 会话提示词与标题同步并落盘")]
    public async Task ApplyPrompt_updates_session_prompt()
    {
        var (vm, files, _) = Build();
        await vm.Ready;
        vm.SelectedPrompt = vm.Prompts.First(p => p.Name == "环境诊断");

        vm.ApplyPromptCommand.Execute(null);
        await vm.SaveAsync();

        vm.CurrentSession!.Title.Should().Be("环境诊断");
        vm.CurrentSession.Model.Prompt.Should().Contain("FlyEnv");
        ReadSaved(files).Sessions[0].Prompt.Should().Contain("FlyEnv");
    }

    [Fact(DisplayName = "提示词：存为模板 → 自定义模板入库；同名覆盖；内置不可删")]
    public async Task SaveAndDeletePrompt_rules()
    {
        var (vm, files, _) = Build();
        await vm.Ready;
        vm.CurrentSession!.Title = "我的模板";
        vm.CurrentSession.Model.Prompt = "只回答一句话";

        vm.SavePromptCommand.Execute(null);
        await vm.SaveAsync();

        vm.Prompts.Should().Contain(p => p.Name == "我的模板");
        ReadSaved(files).Prompts.Should().Contain(p => p.Name == "我的模板");

        // 内置模板不可删。
        vm.SelectedPrompt = vm.Prompts.First(p => p.Name == "环境诊断");
        vm.DeletePromptCommand.Execute(null);
        vm.Status.Should().Contain("内置");
        vm.Prompts.Should().Contain(p => p.Name == "环境诊断");

        // 自定义可删。
        vm.SelectedPrompt = vm.Prompts.First(p => p.Name == "我的模板");
        vm.DeletePromptCommand.Execute(null);
        await vm.SaveAsync();
        vm.Prompts.Should().NotContain(p => p.Name == "我的模板");
        ReadSaved(files).Prompts.Should().BeEmpty();
    }

    [Fact(DisplayName = "删除会话：删当前后切到相邻会话；删空后自动新建")]
    public async Task DeleteSession_switches_or_recreates()
    {
        var (vm, _, _) = Build();
        await vm.Ready;
        vm.NewSessionCommand.Execute(null);
        vm.Sessions.Should().HaveCount(2);

        vm.DeleteSessionCommand.Execute(null);

        vm.Sessions.Should().ContainSingle();
        vm.CurrentSession.Should().NotBeNull();

        vm.DeleteSessionCommand.Execute(null);

        vm.Sessions.Should().ContainSingle("删空后自动补一个空会话");
        vm.CurrentSession!.Title.Should().Be("新会话");
    }

    [Fact(DisplayName = "清空消息：消息集合清空但会话与提示词保留")]
    public async Task ClearMessages_keeps_session()
    {
        var (vm, files, handler) = Build();
        await vm.Ready;
        vm.Model = "m";
        handler.ChatLines = ["""{"message":{"content":"ok"},"done":true}"""];
        vm.Input = "q";
        await vm.SendCommand.ExecuteAsync(null);
        vm.Messages.Should().HaveCount(2);

        vm.ClearMessagesCommand.Execute(null);

        vm.Messages.Should().BeEmpty();
        vm.CurrentSession.Should().NotBeNull();
        await vm.SaveAsync();
        ReadSaved(files).Sessions[0].Messages.Should().BeEmpty();
    }
}
