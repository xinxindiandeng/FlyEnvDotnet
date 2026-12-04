using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FlyEnv.Ui.ViewModels;

namespace FlyEnv.Ui.Views;

/// <summary>
/// AI 助手页 code-behind：UI 在 <c>AiChatView.axaml</c>；本文件只做两件事——
/// 注入 VM、跟随流式输出自动滚到底部（VM 不引 Avalonia 类型，滚动属视图职责）。
/// </summary>
public partial class AiChatView : UserControl
{
    private AiChatViewModel? _vm;

    /// <summary>设计器预览用（运行时请用带参构造；仅加载 XAML 壳）。</summary>
    public AiChatView() => InitializeComponent();

    /// <summary>构造并绑定 VM（同时挂上自动滚动）。</summary>
    /// <param name="vm">AI 助手 VM。</param>
    public AiChatView(AiChatViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Attach(vm);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void Attach(AiChatViewModel vm)
    {
        _vm = vm;
        vm.Messages.CollectionChanged += OnMessagesChanged;
        foreach (var message in vm.Messages)
            message.PropertyChanged += OnMessageChanged;
        DetachedFromVisualTree += (_, _) => Detach();
    }

    private void Detach()
    {
        if (_vm is null)
            return;

        _vm.Messages.CollectionChanged -= OnMessagesChanged;
        foreach (var message in _vm.Messages)
            message.PropertyChanged -= OnMessageChanged;
        _vm = null;
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (AiChatMessageVm message in e.OldItems)
                message.PropertyChanged -= OnMessageChanged;
        }
        if (e.NewItems is not null)
        {
            foreach (AiChatMessageVm message in e.NewItems)
                message.PropertyChanged += OnMessageChanged;
        }
        ScrollToEnd();
    }

    // 流式输出逐块追加正文：跟随滚动（Background 优先级避免阻塞渲染）。
    private void OnMessageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AiChatMessageVm.Content))
            ScrollToEnd();
    }

    private void ScrollToEnd()
        => Dispatcher.UIThread.Post(
            () => this.FindControl<ScrollViewer>("ChatScroll")?.ScrollToEnd(),
            DispatcherPriority.Background);
}
