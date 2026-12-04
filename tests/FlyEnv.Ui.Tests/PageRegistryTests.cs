using FlyEnv.Ui.Navigation;

namespace FlyEnv.Ui.Tests;

/// <summary>页面注册表契约：菜单顺序由 Order/Id 稳定决定，不依赖字典枚举顺序。</summary>
[Trait("Category", "Unit")]
public class PageRegistryTests
{
    [Fact(DisplayName = "PageRegistry：Order 优先、Id 兜底，分组与全量一致")]
    public void Ordering_IsDeterministic()
    {
        var registry = new PageRegistry();
        registry.Register(Page("global:z", order: 20));
        registry.Register(Page("global:a", order: 20));
        registry.Register(Page("global:m", order: 10));

        registry.ByGroup("global").Select(d => d.Id).Should().Equal("global:m", "global:a", "global:z");
        registry.All().Select(d => d.Id).Should().Equal("global:m", "global:a", "global:z");
    }

    private static PageDescriptor Page(string id, int order) => new()
    {
        Id = id,
        Title = id,
        Group = "global",
        Order = order,
        Factory = () => new StubPage(),
    };

    private sealed class StubPage : IPageComponent
    {
        public string Id => "stub";
        public string Title => "stub";
        public string Icon => "";
        public Avalonia.Controls.Control View => null!;
        public void OnActivated() { }
        public void OnDeactivated() { }
        public void Dispose() { }
    }
}
