using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlyEnv.Application.Ai;

namespace FlyEnv.Ui.ViewModels;

/// <summary>一条消息的展示模型（流式期间 <see cref="Content"/> 持续追加触发重绘）。</summary>
public sealed partial class AiChatMessageVm : ObservableObject
{
    /// <summary>构造消息展示模型。</summary>
    /// <param name="model">持久化消息。</param>
    public AiChatMessageVm(AiChatMessage model)
    {
        Model = model;
        _content = model.Content;
        _error = model.Error;
    }

    /// <summary>底层消息（保存时回写）。</summary>
    public AiChatMessage Model { get; }

    /// <summary>是否用户消息（决定气泡左右/配色）。</summary>
    public bool IsUser => Model.Role == "user";

    /// <summary>是否助手消息（决定是否显示模型名/流式光标）。</summary>
    public bool IsAssistant => Model.Role == "assistant";

    /// <summary>角色标签（You / AI）。</summary>
    public string RoleLabel => IsUser ? "You" : "AI";

    /// <summary>气泡对齐方向（用户靠右；字符串便于 XAML 直接绑定，VM 不引 Avalonia 类型）。</summary>
    public string BubbleAlign => IsUser ? "Right" : "Left";

    /// <summary>正文（流式期间逐块追加）。</summary>
    [ObservableProperty]
    private string _content;

    /// <summary>失败原因（非空时正文区显示错误样式）。</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>是否有错误（XAML 样式类绑定）。</summary>
    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>渲染文本：有错误时展示错误行（正文保留在 <see cref="Content"/>）。</summary>
    public string Display => HasError ? $"⚠ {Error}" : Content;

    partial void OnContentChanged(string value)
    {
        Model.Content = value;
        OnPropertyChanged(nameof(Display));
    }

    partial void OnErrorChanged(string? value)
    {
        Model.Error = value;
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(Display));
    }
}

/// <summary>会话列表项（标题/更新时间可编辑并即时落盘）。</summary>
public sealed partial class AiChatSessionVm : ObservableObject
{
    /// <summary>构造会话展示模型。</summary>
    /// <param name="model">持久化会话。</param>
    public AiChatSessionVm(AiChatSession model) => Model = model;

    /// <summary>底层会话（消息列表由页 VM 单独投影）。</summary>
    public AiChatSession Model { get; }

    /// <summary>标题（可编辑）。</summary>
    public string Title
    {
        get => Model.Title;
        set
        {
            if (Model.Title == value)
                return;
            Model.Title = value;
            OnPropertyChanged();
        }
    }

    /// <summary>更新时间文本（本地短格式）。</summary>
    public string UpdatedText => Model.UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.CurrentCulture);
}

/// <summary>
/// AI 助手页 VM（对齐 demo AI 组件核心面：Ollama 流式对话 + 提示词模板 + 会话持久化）。
/// 不迁移 demo 的 macOS 专属引导修复 Task（Homebrew/MacPorts/PHP7 等）与图片上传。
/// VM 无 Avalonia 依赖，可单测（Ollama 客户端注入，测试用桩 handler）。
/// </summary>
public sealed partial class AiChatViewModel : ObservableObject, IDisposable
{
    private readonly string _path;
    private readonly Func<string, CancellationToken, Task<string>> _readFile;
    private readonly Func<string, string, CancellationToken, Task> _writeFile;
    private readonly OllamaClient _client;
    private readonly List<AiPrompt> _customPrompts = [];
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _sendCts;
    private bool _loading;

    /// <summary>会话列表（按更新时间倒序）。</summary>
    public ObservableCollection<AiChatSessionVm> Sessions { get; } = [];

    /// <summary>当前会话的消息（用户 + 助手）。</summary>
    public ObservableCollection<AiChatMessageVm> Messages { get; } = [];

    /// <summary>是否有消息（空态占位用）。</summary>
    public bool HasMessages => Messages.Count > 0;

    /// <summary>已安装模型（<see cref="RefreshModelsCommand"/> 拉取）。</summary>
    public ObservableCollection<string> Models { get; } = [];

    /// <summary>提示词模板（内置 + 自定义）。</summary>
    public ObservableCollection<AiPrompt> Prompts { get; } = [];

    /// <summary>Ollama 服务地址（保存即生效）。</summary>
    [ObservableProperty]
    private string _serverUrl = AiChatDefaults.ServerUrl;

    /// <summary>选中模型。</summary>
    [ObservableProperty]
    private string _model = string.Empty;

    /// <summary>输入框内容。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _input = string.Empty;

    /// <summary>采样温度。</summary>
    [ObservableProperty]
    private double _temperature = AiChatDefaults.DefaultTemperature;

    /// <summary>状态行（连接/保存/错误提示）。</summary>
    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>是否正在生成（控制发送/停止按钮与输入可用性）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    private bool _isBusy;

    /// <summary>当前会话（null=空态）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteSessionCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyPromptCommand))]
    private AiChatSessionVm? _currentSession;

    /// <summary>选中的提示词模板。</summary>
    [ObservableProperty]
    private AiPrompt? _selectedPrompt;

    /// <summary>是否展开连接设置区。</summary>
    [ObservableProperty]
    private bool _showSettings;

    /// <summary>持久化文件路径（界面提示用）。</summary>
    public string StorePath => _path;

    /// <summary>首次加载任务（单测可等待；界面无需关心）。</summary>
    public Task Ready { get; }

    /// <summary>构造 AI 助手 VM。</summary>
    /// <param name="path">持久化文件路径（ai-chats.json）。</param>
    /// <param name="readFile">读文件委托（文件缺失返回 "{}"）。</param>
    /// <param name="writeFile">写文件委托（原子写）。</param>
    /// <param name="client">Ollama 客户端。</param>
    public AiChatViewModel(
        string path,
        Func<string, CancellationToken, Task<string>> readFile,
        Func<string, string, CancellationToken, Task> writeFile,
        OllamaClient client)
    {
        _path = path;
        _readFile = readFile;
        _writeFile = writeFile;
        _client = client;
        Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMessages));
        _loading = true;
        Ready = LoadAsync(CancellationToken.None);
    }

    /// <summary>加载会话与提示词（损坏/缺失时用空文档，不阻塞页面）。</summary>
    /// <param name="ct">取消令牌。</param>
    private async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            var text = await _readFile(_path, ct).ConfigureAwait(true);
            var result = Parse(text);
            Apply(result);
            if (!string.IsNullOrEmpty(result.Error))
                Status = string.Format(CultureInfo.CurrentCulture, UiStrings.AiLoadFailed, result.Error);
        }
        catch (Exception ex)
        {
            Status = FailureText.FromException(UiStrings.AiLoadFailed, ex).Text;
        }
        finally
        {
            _loading = false;
        }
    }

    // 解析文档（复用 AiChatStore 的归一化；文件内容为 "{}" 时得到默认文档）。
    private static AiChatLoadResult Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new AiChatLoadResult();
        try
        {
            var document = JsonSerializer.Deserialize<AiChatDocument>(text, StoreOptions) ?? new AiChatDocument();
            return new AiChatLoadResult { Document = AiChatStore.Normalize(document), FileExists = true };
        }
        catch (JsonException ex)
        {
            return new AiChatLoadResult { FileExists = true, Error = FailureText.FromException("invalid json: {0}", ex).Text };
        }
    }

    private static readonly JsonSerializerOptions StoreOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private void Apply(AiChatLoadResult result)
    {
        var document = result.Document;
        ServerUrl = document.ServerUrl;
        Model = document.Model;
        if (!string.IsNullOrWhiteSpace(Model))
            Models.Add(Model);

        Sessions.Clear();
        foreach (var session in document.Sessions)
            Sessions.Add(new AiChatSessionVm(session));

        _customPrompts.Clear();
        _customPrompts.AddRange(document.Prompts);
        RebuildPrompts();

        if (Sessions.Count > 0)
            CurrentSession = Sessions[0];
        else
            NewSession();
    }

    private void RebuildPrompts()
    {
        Prompts.Clear();
        foreach (var prompt in AiChatDefaults.BuiltinPrompts)
            Prompts.Add(prompt);
        foreach (var prompt in _customPrompts)
            Prompts.Add(prompt);
        SelectedPrompt = Prompts.FirstOrDefault();
    }

    /// <summary>新建会话（插入列表首位并切换）。</summary>
    [RelayCommand]
    private void NewSession()
    {
        var session = new AiChatSession
        {
            Id = Guid.NewGuid().ToString("n"),
            Title = UiStrings.AiNewChat,
            UpdatedAt = DateTimeOffset.Now,
        };
        var vm = new AiChatSessionVm(session);
        Sessions.Insert(0, vm);
        CurrentSession = vm;
        ProjectMessages(session);
        Status = string.Empty;
        _ = SaveAsync();
    }

    /// <summary>删除当前会话（至少保留一个空会话）。</summary>
    [RelayCommand(CanExecute = nameof(HasSession))]
    private void DeleteSession()
    {
        if (CurrentSession is null)
            return;

        var index = Sessions.IndexOf(CurrentSession);
        Sessions.Remove(CurrentSession);
        if (Sessions.Count == 0)
        {
            NewSession();
            return;
        }

        CurrentSession = Sessions[Math.Clamp(index, 0, Sessions.Count - 1)];
        _ = SaveAsync();
    }

    private bool HasSession() => CurrentSession is not null;

    partial void OnCurrentSessionChanged(AiChatSessionVm? value)
    {
        if (value is null)
        {
            Messages.Clear();
            return;
        }
        ProjectMessages(value.Model);
    }

    // 会话消息 → 展示集合（切会话时重建）。
    private void ProjectMessages(AiChatSession session)
    {
        Messages.Clear();
        foreach (var message in session.Messages)
            Messages.Add(new AiChatMessageVm(message));
    }

    /// <summary>应用提示词模板到当前会话（标题同步为模板名，对齐 demo updateCurrentChatPrompt）。</summary>
    [RelayCommand(CanExecute = nameof(CanApplyPrompt))]
    private void ApplyPrompt()
    {
        if (CurrentSession is null || SelectedPrompt is null)
            return;
        CurrentSession.Model.Prompt = SelectedPrompt.Content;
        if (!string.IsNullOrWhiteSpace(SelectedPrompt.Name))
            CurrentSession.Title = SelectedPrompt.Name;
        Status = string.Format(CultureInfo.CurrentCulture, UiStrings.AiPromptApplied, SelectedPrompt.Name);
        _ = SaveAsync();
    }

    private bool CanApplyPrompt() => CurrentSession is not null && SelectedPrompt is not null;

    /// <summary>把当前会话的提示词保存为自定义模板（同名覆盖）。</summary>
    [RelayCommand]
    private void SavePrompt()
    {
        if (CurrentSession is null)
            return;

        var name = CurrentSession.Title.Trim();
        var content = CurrentSession.Model.Prompt.Trim();
        if (name.Length == 0 || content.Length == 0)
        {
            Status = UiStrings.AiPromptEmpty;
            return;
        }

        var existing = _customPrompts.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            existing.Content = content;
        else
            _customPrompts.Add(new AiPrompt { Id = Guid.NewGuid().ToString("n"), Name = name, Content = content });

        RebuildPrompts();
        Status = string.Format(CultureInfo.CurrentCulture, UiStrings.AiPromptSaved, name);
        _ = SaveAsync();
    }

    /// <summary>删除选中的自定义模板（内置模板不可删）。</summary>
    [RelayCommand]
    private void DeletePrompt()
    {
        if (SelectedPrompt is null)
            return;
        if (AiChatDefaults.BuiltinPrompts.Any(p => p.Id == SelectedPrompt.Id))
        {
            Status = UiStrings.AiPromptBuiltin;
            return;
        }

        _customPrompts.RemoveAll(p => p.Id == SelectedPrompt.Id);
        RebuildPrompts();
        _ = SaveAsync();
    }

    /// <summary>拉取模型列表（连接测试；失败时状态行给出原因）。</summary>
    [RelayCommand]
    private async Task RefreshModelsAsync()
    {
        Status = UiStrings.AiConnecting;
        try
        {
            var models = await _client.ListModelsAsync(ServerUrl, CancellationToken.None).ConfigureAwait(true);
            Models.Clear();
            foreach (var name in models)
                Models.Add(name);

            if (models.Count == 0)
            {
                Status = UiStrings.AiNoModels;
                return;
            }

            if (string.IsNullOrWhiteSpace(Model) || !models.Contains(Model, StringComparer.OrdinalIgnoreCase))
                Model = models[0];
            Status = string.Format(CultureInfo.CurrentCulture, UiStrings.AiModelsLoaded, models.Count);
            await SaveAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Status = FailureText.FromException(UiStrings.AiConnectFailed, ex).Text;
        }
    }

    private bool CanSend() => !IsBusy && !string.IsNullOrWhiteSpace(Input);

    /// <summary>发送当前输入（追加用户消息 → 流式追加助手消息 → 落盘）。</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (CurrentSession is null)
            return;

        var text = Input.Trim();
        if (text.Length == 0)
            return;

        if (string.IsNullOrWhiteSpace(Model))
        {
            Status = UiStrings.AiNeedModel;
            return;
        }

        var session = CurrentSession.Model;
        var user = new AiChatMessage { Role = "user", Content = text, At = DateTimeOffset.Now };
        session.Messages.Add(user);
        Messages.Add(new AiChatMessageVm(user));
        Input = string.Empty;

        // 首条用户消息即会话标题（对齐 demo 默认行为）。
        if (session.Messages.Count(m => m.Role == "user") == 1)
            CurrentSession.Title = text.Length <= 24 ? text : text[..24];

        // 上下文在追加助手占位之前取：避免把空 assistant 消息发给模型。
        var context = session.Messages.Where(m => m.Error is null && m.Role != "system").ToList();

        var assistant = new AiChatMessage
        {
            Role = "assistant",
            Content = string.Empty,
            Model = Model,
            At = DateTimeOffset.Now,
        };
        session.Messages.Add(assistant);
        var assistantVm = new AiChatMessageVm(assistant);
        Messages.Add(assistantVm);

        IsBusy = true;
        Status = UiStrings.AiThinking;
        _sendCts?.Dispose();
        _sendCts = new CancellationTokenSource();
        var ct = _sendCts.Token;

        try
        {
            await foreach (var chunk in _client
                               .ChatStreamAsync(ServerUrl, Model, context, session.Prompt, Temperature, ct)
                               .ConfigureAwait(true))
            {
                assistantVm.Content += chunk;
            }
            Status = string.Empty;
        }
        catch (OperationCanceledException)
        {
            Status = UiStrings.AiStopped;
        }
        catch (Exception ex)
        {
            // 状态栏：前缀 + 异常类型（不裸奔正文）。气泡是对话面板（原始 I/O 面），
            // 用户问的那句话失败在哪必须说出来——正文直出，`ui-raw` 让闸门放行。
            var (failText, reason) = FailureText.FromException(UiStrings.AiSendFailed, ex);
            assistantVm.Error = reason; // ui-raw
            Status = failText;
        }
        finally
        {
            IsBusy = false;
            session.UpdatedAt = DateTimeOffset.Now;
            await SaveAsync().ConfigureAwait(true);
        }
    }

    private bool CanStop() => IsBusy;

    /// <summary>停止生成（保留已产出的部分文本）。</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        try
        {
            _sendCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已结束：忽略。
        }
    }

    /// <summary>清空当前会话消息（保留会话与提示词）。</summary>
    [RelayCommand]
    private void ClearMessages()
    {
        if (CurrentSession is null)
            return;
        CurrentSession.Model.Messages.Clear();
        Messages.Clear();
        _ = SaveAsync();
    }

    /// <summary>保存文档（串行化；失败只更新状态行，不影响会话可用）。</summary>
    /// <returns>保存任务。</returns>
    public async Task SaveAsync()
    {
        if (_loading)
            return;

        try
        {
            await _saveGate.WaitAsync().ConfigureAwait(true);
            try
            {
                var document = new AiChatDocument
                {
                    ServerUrl = ServerUrl,
                    Model = Model,
                    Sessions = Sessions.Select(s => s.Model).ToList(),
                    Prompts = [.. _customPrompts],
                };
                await _writeFile(_path, JsonSerializer.Serialize(document, StoreOptions), CancellationToken.None)
                    .ConfigureAwait(true);
            }
            finally
            {
                _saveGate.Release();
            }
        }
        catch (Exception ex)
        {
            Status = FailureText.FromException(UiStrings.AiSaveFailed, ex).Text;
        }
    }

    /// <summary>释放（取消进行中的生成与信号量）。</summary>
    public void Dispose()
    {
        try
        {
            _sendCts?.Cancel();
            _sendCts?.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // 已释放：忽略。
        }
        _sendCts = null;
        _saveGate.Dispose();
    }
}
