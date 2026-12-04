using FlyEnv.Core.Localization;

namespace FlyEnv.Ui;

/// <summary>
/// AI 助手页文案访问器（Ollama 流式对话 + 提示词模板 + 会话持久化）。
/// 文案正文在 <c>Lang/*.json</c>；通用按钮（保存/取消）复用既有 key。
/// </summary>
internal static partial class UiStrings
{
    /// <summary>页面标题：AI 助手。</summary>
    public static string AiTitle => StringCatalog.Get("ui.ai.title");

    /// <summary>页面说明（本地 Ollama 驱动）。</summary>
    public static string AiHint => StringCatalog.Get("ui.ai.hint");

    /// <summary>「会话」列表标题。</summary>
    public static string AiSessionList => StringCatalog.Get("ui.ai.sessionList");

    /// <summary>「新建」会话按钮。</summary>
    public static string AiNewSession => StringCatalog.Get("ui.ai.newSession");

    /// <summary>「删除」会话按钮。</summary>
    public static string AiDeleteSession => StringCatalog.Get("ui.ai.deleteSession");

    /// <summary>「清空」消息按钮。</summary>
    public static string AiClear => StringCatalog.Get("ui.ai.clear");

    /// <summary>新会话默认标题。</summary>
    public static string AiNewChat => StringCatalog.Get("ui.ai.newChat");

    /// <summary>空态占位。</summary>
    public static string AiEmpty => StringCatalog.Get("ui.ai.empty");

    /// <summary>输入框占位。</summary>
    public static string AiInputHint => StringCatalog.Get("ui.ai.inputHint");

    /// <summary>「发送」按钮。</summary>
    public static string AiSend => StringCatalog.Get("ui.ai.send");

    /// <summary>「停止」按钮。</summary>
    public static string AiStop => StringCatalog.Get("ui.ai.stop");

    /// <summary>「连接设置」折叠区标题。</summary>
    public static string AiSettings => StringCatalog.Get("ui.ai.settings");

    /// <summary>字段：服务地址。</summary>
    public static string AiServerUrl => StringCatalog.Get("ui.ai.serverUrl");

    /// <summary>字段：模型。</summary>
    public static string AiModel => StringCatalog.Get("ui.ai.model");

    /// <summary>「刷新模型」按钮。</summary>
    public static string AiRefreshModels => StringCatalog.Get("ui.ai.refreshModels");

    /// <summary>字段：温度。</summary>
    public static string AiTemperature => StringCatalog.Get("ui.ai.temperature");

    /// <summary>「提示词模板」标题。</summary>
    public static string AiPrompt => StringCatalog.Get("ui.ai.prompt");

    /// <summary>「应用」提示词按钮。</summary>
    public static string AiApplyPrompt => StringCatalog.Get("ui.ai.applyPrompt");

    /// <summary>「存为模板」按钮。</summary>
    public static string AiSavePrompt => StringCatalog.Get("ui.ai.savePrompt");

    /// <summary>「删除模板」按钮。</summary>
    public static string AiDeletePrompt => StringCatalog.Get("ui.ai.deletePrompt");

    /// <summary>连接中状态。</summary>
    public static string AiConnecting => StringCatalog.Get("ui.ai.connecting");

    /// <summary>已连接但无模型。</summary>
    public static string AiNoModels => StringCatalog.Get("ui.ai.noModels");

    /// <summary>已加载模型数（{0}=数量）。</summary>
    public static string AiModelsLoaded => StringCatalog.Get("ui.ai.modelsLoaded");

    /// <summary>连接失败（{0}=原因）。</summary>
    public static string AiConnectFailed => StringCatalog.Get("ui.ai.connectFailed");

    /// <summary>未选择模型的提示。</summary>
    public static string AiNeedModel => StringCatalog.Get("ui.ai.needModel");

    /// <summary>生成中状态。</summary>
    public static string AiThinking => StringCatalog.Get("ui.ai.thinking");

    /// <summary>已停止生成。</summary>
    public static string AiStopped => StringCatalog.Get("ui.ai.stopped");

    /// <summary>发送失败（{0}=原因）。</summary>
    public static string AiSendFailed => StringCatalog.Get("ui.ai.sendFailed");

    /// <summary>保存失败（{0}=原因）。</summary>
    public static string AiSaveFailed => StringCatalog.Get("ui.ai.saveFailed");

    /// <summary>加载失败（{0}=原因）。</summary>
    public static string AiLoadFailed => StringCatalog.Get("ui.ai.loadFailed");

    /// <summary>已应用提示词（{0}=模板名）。</summary>
    public static string AiPromptApplied => StringCatalog.Get("ui.ai.promptApplied");

    /// <summary>提示词为空（标题或正文缺失）。</summary>
    public static string AiPromptEmpty => StringCatalog.Get("ui.ai.promptEmpty");

    /// <summary>已保存提示词（{0}=模板名）。</summary>
    public static string AiPromptSaved => StringCatalog.Get("ui.ai.promptSaved");

    /// <summary>内置提示词不可删除。</summary>
    public static string AiPromptBuiltin => StringCatalog.Get("ui.ai.promptBuiltin");
}
