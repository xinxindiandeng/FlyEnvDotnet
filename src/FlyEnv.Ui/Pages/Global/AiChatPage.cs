using Avalonia.Controls;
using FlyEnv.Ui.ViewModels;
using FlyEnv.Ui.Views;

namespace FlyEnv.Ui.Pages.Global;

/// <summary>
/// AI 助手页（global:ai-chat）：Ollama 流式对话 + 提示词模板 + 会话持久化。
/// 对齐 demo AI 组件（Chat/Prompt/OllamaSetup）的核心面；demo 的引导修复 Task 未迁移。
/// </summary>
public sealed class AiChatPage : PageComponentBase
{
    private readonly AiChatView _view;

    /// <summary>构造页面（VM 由组合根注入；单例以保留未发送的输入）。</summary>
    /// <param name="vm">AI 助手 VM。</param>
    public AiChatPage(AiChatViewModel vm) => _view = new AiChatView(vm);

    /// <inheritdoc />
    public override string Id => "global:ai-chat";

    /// <inheritdoc />
    public override string Title => UiStrings.AiTitle;

    /// <inheritdoc />
    public override string Icon => "🤖";

    /// <inheritdoc />
    public override Control View => _view;
}
