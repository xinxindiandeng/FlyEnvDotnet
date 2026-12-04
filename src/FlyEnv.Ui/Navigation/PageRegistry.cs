namespace FlyEnv.Ui.Navigation;

/// <summary>页面注册表（导航层：注册/查找/分组）。</summary>
public interface IPageRegistry
{
    /// <summary>注册页面描述符（同 Id 覆盖）。</summary>
    void Register(PageDescriptor descriptor);

    /// <summary>注销页面（自定义模块删除/改名后清理旧页面；不存在亦不报错）。</summary>
    /// <param name="id">页面标识。</param>
    void Unregister(string id);

    /// <summary>按 Id 查找。</summary>
    PageDescriptor? Find(string id);

    /// <summary>按分组列出（group=null 全部）。</summary>
    IReadOnlyList<PageDescriptor> ByGroup(string? group);

    /// <summary>全部页面（按注册顺序）。</summary>
    IReadOnlyList<PageDescriptor> All();
}

/// <summary>默认注册表实现（线程安全，内存表）。</summary>
public sealed class PageRegistry : IPageRegistry
{
    private readonly Dictionary<string, PageDescriptor> _map = new();
    private readonly object _gate = new();

    public void Register(PageDescriptor descriptor)
    {
        lock (_gate)
            _map[descriptor.Id] = descriptor;
    }

    public void Unregister(string id)
    {
        lock (_gate)
            _map.Remove(id);
    }

    public PageDescriptor? Find(string id)
    {
        lock (_gate)
            return _map.TryGetValue(id, out var d) ? d : null;
    }

    public IReadOnlyList<PageDescriptor> ByGroup(string? group)
    {
        lock (_gate)
            return _map.Values
                .Where(d => group is null || d.Group == group)
                .OrderBy(d => d.Order)
                .ThenBy(d => d.Id, StringComparer.Ordinal)
                .ToArray();
    }

    public IReadOnlyList<PageDescriptor> All()
    {
        lock (_gate)
            return _map.Values
                .OrderBy(d => d.Order)
                .ThenBy(d => d.Id, StringComparer.Ordinal)
                .ToArray();
    }
}
