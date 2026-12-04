using FlyEnv.Application.Packages;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// SourceRegistry 契约测试：内置源优先、自定义源按 scopes 过滤、ListAll 全量枚举。
/// </summary>
public class SourceRegistryTests
{
    private static SourceRegistry Build()
    {
        var builtin = new StubSource("builtin.x");
        var configs = new[]
        {
            new CustomSourceConfig { SourceId = "custom.php", Kind = PackageSourceKind.UrlTemplate, Scopes = ["php"] },
            new CustomSourceConfig { SourceId = "custom.all", Kind = PackageSourceKind.UrlTemplate, Scopes = [] },
        };
        return new SourceRegistry(builtin, configs);
    }

    [Fact(DisplayName = "Resolve(php)：内置优先 + 作用域匹配的自定义源")]
    public void Resolve_Php_BuiltinFirstThenScoped()
    {
        var registry = Build();
        var resolved = registry.Resolve(new ModuleFlag("php"));

        resolved.Should().HaveCount(3);
        resolved[0].SourceId.Should().Be("builtin.x");
        resolved.Select(s => s.SourceId).Should().ContainInOrder("builtin.x", "custom.php", "custom.all");
    }

    [Fact(DisplayName = "Resolve(nginx)：排除不匹配作用域的自定义源")]
    public void Resolve_Nginx_ExcludesScopedOut()
    {
        var registry = Build();
        var resolved = registry.Resolve(new ModuleFlag("nginx"));

        resolved.Should().HaveCount(2);
        resolved.Select(s => s.SourceId).Should().BeEquivalentTo(new[] { "builtin.x", "custom.all" });
    }

    [Fact(DisplayName = "ListAll：返回全部已注册源（内置 + 自定义）")]
    public void ListAll_ReturnsEverything()
    {
        var registry = Build();
        registry.ListAll().Should().HaveCount(3);
    }
}
