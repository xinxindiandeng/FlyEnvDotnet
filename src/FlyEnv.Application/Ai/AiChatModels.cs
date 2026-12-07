namespace FlyEnv.Application.Ai;

/// <summary>
/// AI 对话文档模型（<c>ai-chats.json</c>）：服务地址 + 选中模型 + 会话列表 + 提示词模板。
/// 对齐 demo AI 组件（Ollama 流式对话 + Prompt 模板 + 会话持久化），去掉 demo 的
/// macOS 专属引导修复 Task（Homebrew/MacPorts 等）。
/// </summary>
public static class AiChatDefaults
{
    /// <summary>默认 Ollama 服务地址（本机 11434）。</summary>
    public const string ServerUrl = "http://127.0.0.1:11434";

    /// <summary>持久化文件名（位于运行目录根）。</summary>
    public const string FileName = "ai-chats.json";

    /// <summary>会话数上限（超出时淘汰最久未更新的会话）。</summary>
    public const int MaxSessions = 50;

    /// <summary>单会话消息数上限（超出时从最旧的用户消息起裁剪）。</summary>
    public const int MaxMessagesPerSession = 200;

    /// <summary>默认采样温度（对齐 demo AIBase.temperature）。</summary>
    public const double DefaultTemperature = 0.7;

    /// <summary>内置提示词模板（会话可选用；对齐 demo Prompt 面板的用途）。</summary>
    public static IReadOnlyList<AiPrompt> BuiltinPrompts { get; } =
    [
        new AiPrompt
        {
            Id = "builtin-diagnose",
            Name = ApplicationStrings.AiPromptDiagnose,
            Content = "你是 FlyEnv 的开发环境助手。用户会描述本地服务（Nginx/Apache/MySQL/PHP/Redis 等）"
                + "启动失败或访问异常的现象。请按「可能原因 → 排查命令 → 修复步骤」给出简洁可执行的建议，"
                + "命令使用当前操作系统的写法，不确定时先让用户提供日志片段。",
        },
        new AiPrompt
        {
            Id = "builtin-config",
            Name = ApplicationStrings.AiPromptConfig,
            Content = "你是服务器配置助手。根据用户给出的需求生成 Nginx / Apache / PHP / MySQL 配置片段，"
                + "只输出配置本身并附一段简短说明；涉及路径时使用占位符（如 {root}）并说明替换规则。",
        },
        new AiPrompt
        {
            Id = "builtin-explain",
            Name = ApplicationStrings.AiPromptExplain,
            Content = "你是命令行助手。解释用户给出的命令/脚本的每一部分作用，指出潜在风险（删除、覆盖、提权），"
                + "并在必要时给出更安全的等价写法。",
        },
    ];
}

/// <summary>一条对话消息（角色 + 正文；失败时带错误文本）。</summary>
public sealed class AiChatMessage
{
    /// <summary>角色：<c>user</c> / <c>assistant</c> / <c>system</c>。</summary>
    public string Role { get; set; } = "user";

    /// <summary>正文（流式期间持续追加）。</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>产出该消息的模型（assistant 消息记录）。</summary>
    public string? Model { get; set; }

    /// <summary>失败原因（非空表示该轮失败；渲染为错误行，不参与后续上下文）。</summary>
    public string? Error { get; set; }

    /// <summary>时间戳（会话列表排序与「最后更新」显示）。</summary>
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}

/// <summary>一个会话（标题 + 系统提示词 + 消息列表）。</summary>
public sealed class AiChatSession
{
    /// <summary>会话标识（GUID 字符串）。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>标题（默认取首条用户消息前 24 字）。</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>系统提示词（空=不发送 system 消息）。</summary>
    public string Prompt { get; set; } = string.Empty;

    /// <summary>消息列表（按时间正序）。</summary>
    public List<AiChatMessage> Messages { get; set; } = [];

    /// <summary>最后更新时间（会话列表按它倒序）。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>提示词模板（内置 + 用户自定义）。</summary>
public sealed class AiPrompt
{
    /// <summary>模板标识。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>显示名。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>提示词正文。</summary>
    public string Content { get; set; } = string.Empty;
}

/// <summary><c>ai-chats.json</c> 根文档。</summary>
public sealed class AiChatDocument
{
    /// <summary>文件格式版本（演进用）。</summary>
    public int Version { get; set; } = 1;

    /// <summary>Ollama 服务地址（空=默认本机）。</summary>
    public string ServerUrl { get; set; } = AiChatDefaults.ServerUrl;

    /// <summary>选中模型（空=未选择，发送前需先拉取模型列表）。</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>会话列表（按 UpdatedAt 倒序存盘）。</summary>
    public List<AiChatSession> Sessions { get; set; } = [];

    /// <summary>用户自定义提示词（内置模板不入盘）。</summary>
    public List<AiPrompt> Prompts { get; set; } = [];
}
