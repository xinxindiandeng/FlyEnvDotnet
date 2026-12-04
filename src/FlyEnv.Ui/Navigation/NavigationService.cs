using Avalonia.Controls;
using FlyEnv.Ui.Controls;

namespace FlyEnv.Ui.Navigation;

/// <summary>
/// 默认导航服务实现（导航层核心）。
/// Navigate(id)：解析注册表 → 命中缓存则复用（保留页签/滚动/日志状态，P0-2），
/// 未命中经 Factory 惰性创建 → 释放上一页激活态（OnDeactivated，不销毁）→ 挂载 → OnActivated。
/// 缓存为 LRU（上限 <see cref="MaxCachedPages"/>），淘汰或服务释放时才 Dispose。
/// 异常/未注册 → 占位（不崩主窗口）。
/// </summary>
public sealed class NavigationService : INavigationService, IDisposable
{
    /// <summary>缓存页上限（LRU 淘汰；8 页覆盖常用全局页 + 最近模块页，内存可控）。</summary>
    private const int MaxCachedPages = 8;

    private readonly IPageRegistry _registry;
    private readonly Dictionary<string, IPageComponent> _cache = new();
    private readonly List<string> _lruOrder = new(); // 最旧在前，最新在后。
    private ContentControl? _content;
    private IPageComponent? _current;

    /// <summary>构造导航服务。</summary>
    /// <param name="registry">页面注册表。</param>
    public NavigationService(IPageRegistry registry)
    {
        _registry = registry;
    }

    /// <summary>绑定内容容器（Shell ContentRegion 装配完成后注入；规避循环依赖）。</summary>
    public void Attach(ContentControl content) => _content = content;

    /// <inheritdoc />
    public IPageComponent? Current => _current;

    /// <inheritdoc />
    public event Action<IPageComponent?>? CurrentChanged;

    /// <inheritdoc />
    public void Navigate(string id)
    {
        try
        {
            var descriptor = _registry.Find(id);
            if (descriptor is null)
            {
                Serilog.Log.Warning("[nav] navigate unknown page: id={Id}", id); // FUNC-10：可诊断
                ShowPlaceholder();
                return;
            }

            // 缓存命中复用（切回不丢 tab/滚动/日志状态）；未命中才走 Factory 创建。
            if (!_cache.TryGetValue(id, out var next))
            {
                next = descriptor.Factory();
                _cache[id] = next;
                TouchLru(id);
            }
            else
            {
                TouchLru(id);
            }

            // 切出页仅失活（保留在缓存中），不再销毁——这是"状态保留"的关键。
            if (_current is not null && !ReferenceEquals(_current, next))
                _current.OnDeactivated();

            _current = next;
            if (_content is not null)
                _content.Content = next.View;
            next.OnActivated();
            CurrentChanged?.Invoke(next);
            EvictOverflow(); // 创建新页后可能超出上限，淘汰最旧。
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[nav] navigate failed: id={Id}", id); // FUNC-10：异常落日志，诊断页可查
            ShowPlaceholder(); // 组件构造/激活异常不崩主窗口（降级占位）
        }
    }

    // LRU 触达：移到队尾（最新）。
    private void TouchLru(string id)
    {
        _lruOrder.Remove(id);
        _lruOrder.Add(id);
    }

    // 超上限淘汰最旧页（Dispose；当前页不淘汰——它是最新，仅在 Max=1 的极端情况可能触界）。
    private void EvictOverflow()
    {
        while (_lruOrder.Count > MaxCachedPages)
        {
            var oldest = _lruOrder[0];
            _lruOrder.RemoveAt(0);
            if (_cache.Remove(oldest, out var evicted) && !ReferenceEquals(evicted, _current))
            {
                evicted.OnDeactivated();
                evicted.Dispose();
            }
        }
    }

    // 未注册/异常 → 占位面板（不白屏）；当前页仅失活，保留缓存以便切回。
    private void ShowPlaceholder()
    {
        try
        {
            _current?.OnDeactivated();
        }
        catch (Exception) { /* 释放异常不掩盖占位 */ }
        _current = null;
        if (_content is not null)
        {
            _content.Content = new PageCardControl
            {
                Child = new PlaceholderControl { Text = UiStrings.PlaceholderDetail, Hint = UiStrings.PlaceholderDetailHint },
            };
        }
        CurrentChanged?.Invoke(null);
    }

    /// <summary>释放全部缓存页与当前页（窗口关闭时调用）。</summary>
    public void Dispose()
    {
        try
        {
            _current?.OnDeactivated();
        }
        catch (Exception) { /* 释放异常不掩盖关停 */ }
        foreach (var page in _cache.Values)
        {
            if (ReferenceEquals(page, _current))
                continue; // 当前页在上方已失活，避免重复。
            try
            {
                page.OnDeactivated();
                page.Dispose();
            }
            catch (Exception) { /* 单页释放异常不掩盖关停 */ }
        }
        _current?.Dispose();
        _cache.Clear();
        _lruOrder.Clear();
        _current = null;
    }
}
