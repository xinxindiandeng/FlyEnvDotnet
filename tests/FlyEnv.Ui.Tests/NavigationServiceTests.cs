using FlyEnv.Ui.Navigation;

namespace FlyEnv.Ui.Tests;

/// <summary>
/// 导航页缓存单测（P0-2 改法第三条：消除"切走即销毁"丢状态）。
/// 覆盖：缓存命中复用同一实例（Factory 只调一次）、切出仅失活不销毁、
/// LRU 超限淘汰最旧页（Dispose 且可重建）、未知 Id/Factory 异常降级占位、
/// 服务释放时清空全部缓存页。
/// 注：测试不 Attach 内容容器，Navigate 不触碰 View/占位控件（Avalonia 无关）。
/// </summary>
public sealed class NavigationServiceTests
{
    // ---- 测试替身 ----

    /// <summary>页面组件替身：记录生命周期调用序列。</summary>
    private sealed class StubPage : IPageComponent
    {
        public List<string> Calls { get; } = new();
        public string Id { get; }
        public string Title => Id;
        public string Icon => "";
        public Avalonia.Controls.Control View => null!; // 未挂容器，Navigate 不会访问 View。
        public StubPage(string id) => Id = id;
        public void OnActivated() => Calls.Add("activated");
        public void OnDeactivated() => Calls.Add("deactivated");
        public void Dispose() => Calls.Add("disposed");
    }

    /// <summary>创建次数可观测的注册表替身：按需登记替身工厂（PageRegistry 是 sealed，组合而非继承）。</summary>
    private sealed class CountingRegistry : IPageRegistry
    {
        private readonly PageRegistry _inner = new();
        public readonly Dictionary<string, List<StubPage>> Created = new();
        public CountingRegistry(params string[] ids)
        {
            foreach (var id in ids)
            {
                var pageId = id;
                Register(new PageDescriptor
                {
                    Id = pageId,
                    Title = pageId,
                    Factory = () =>
                    {
                        var page = new StubPage(pageId);
                        if (!Created.TryGetValue(pageId, out var list))
                            Created[pageId] = list = new List<StubPage>();
                        list.Add(page);
                        return page;
                    },
                });
            }
        }
        public void Register(PageDescriptor descriptor) => _inner.Register(descriptor);
        public void Unregister(string id) => _inner.Unregister(id);
        public PageDescriptor? Find(string id) => _inner.Find(id);
        public IReadOnlyList<PageDescriptor> ByGroup(string? group) => _inner.ByGroup(group);
        public IReadOnlyList<PageDescriptor> All() => _inner.All();
    }

    // ---- 用例 ----

    [Fact]
    public void Navigate_Back_Should_Reuse_Cached_Instance()
    {
        var registry = new CountingRegistry("a", "b");
        using var nav = new NavigationService(registry);

        nav.Navigate("a");
        nav.Navigate("b");
        nav.Navigate("a");

        var instance = Assert.Single(registry.Created["a"]); // Factory 只调一次。
        Assert.Same(instance, nav.Current); // 切回 a：同一实例（tab/滚动/日志状态保留）。
        Assert.Equal(new[] { "activated", "deactivated", "activated" }, instance.Calls);
        Assert.DoesNotContain("disposed", instance.Calls);
    }

    [Fact]
    public void Navigate_Switch_Should_Deactivate_Not_Dispose_Previous()
    {
        var registry = new CountingRegistry("a", "b");
        using var nav = new NavigationService(registry);

        nav.Navigate("a");
        nav.Navigate("b");

        var a = Assert.Single(registry.Created["a"]);
        Assert.Equal(new[] { "activated", "deactivated" }, a.Calls); // 切出仅失活，缓存保留。
        Assert.DoesNotContain("disposed", a.Calls);
    }

    [Fact]
    public void Navigate_Same_Id_Should_Not_Double_Deactivate()
    {
        var registry = new CountingRegistry("a");
        using var nav = new NavigationService(registry);

        nav.Navigate("a");
        nav.Navigate("a"); // 同页重导航：不重复失活。

        var a = Assert.Single(registry.Created["a"]);
        Assert.Same(a, nav.Current);
        Assert.Equal(new[] { "activated", "activated" }, a.Calls);
    }

    [Fact]
    public void Navigate_Overflow_Should_Evict_Oldest_And_Recreate_On_Return()
    {
        var registry = new CountingRegistry("p1", "p2", "p3", "p4", "p5", "p6", "p7", "p8", "p9");
        using var nav = new NavigationService(registry);

        // 上限 8：依次访问 9 页后 p1 被 LRU 淘汰并释放。
        foreach (var id in registry.All().Select(d => d.Id))
            nav.Navigate(id);

        var p1 = Assert.Single(registry.Created["p1"]);
        Assert.Contains("disposed", p1.Calls); // 最旧页已销毁。

        // 回访 p1：缓存未命中 → 重建新实例。
        nav.Navigate("p1");
        Assert.Equal(2, registry.Created["p1"].Count);
        Assert.Same(registry.Created["p1"][1], nav.Current);
    }

    [Fact]
    public void Navigate_Unknown_Id_Should_Show_Placeholder()
    {
        var registry = new CountingRegistry("a");
        using var nav = new NavigationService(registry);
        var placeholderNotified = false;
        nav.CurrentChanged += c => placeholderNotified = c is null;

        nav.Navigate("nope");

        Assert.Null(nav.Current);
        Assert.True(placeholderNotified); // CurrentChanged(null) 已通知。
    }

    [Fact]
    public void Navigate_Factory_Throws_Should_Degrade_To_Placeholder()
    {
        var registry = new PageRegistry();
        registry.Register(new PageDescriptor
        {
            Id = "boom",
            Title = "boom",
            Factory = () => throw new InvalidOperationException("factory failed"),
        });
        using var nav = new NavigationService(registry);

        nav.Navigate("boom");

        Assert.Null(nav.Current); // 不崩主窗口，降级占位。
    }

    [Fact]
    public void Dispose_Should_Dispose_All_Cached_Pages()
    {
        var registry = new CountingRegistry("a", "b", "c");
        var nav = new NavigationService(registry);

        nav.Navigate("a");
        nav.Navigate("b");
        nav.Navigate("c");
        nav.Dispose();

        foreach (var id in new[] { "a", "b", "c" })
        {
            var page = Assert.Single(registry.Created[id]);
            Assert.Contains("deactivated", page.Calls);
            Assert.Contains("disposed", page.Calls); // 当前页 + 缓存页全部释放。
        }
    }
}
