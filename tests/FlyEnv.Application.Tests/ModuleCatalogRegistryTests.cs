using FluentAssertions;
using FlyEnv.Application.Registry;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using Xunit;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 模块注册表的扩展注册/注销契约（自定义模块管理页的热更新依赖）。
/// 决策验证：官方模块（编译期事实）不可在运行期消失，仅扩展注册可注销。
/// </summary>
public class ModuleCatalogRegistryTests
{
    private static readonly ModuleDescriptor Nginx = new()
    {
        Flag = new ModuleFlag("nginx"),
        Category = ModuleCategory.WebServer,
        ImplementationType = "Nginx",
        DisplayName = "Nginx",
    };

    private static ModuleDescriptor Extension(string id) => new()
    {
        Flag = new ModuleFlag(id),
        Category = ModuleCategory.Other,
        ImplementationType = string.Empty,
        DisplayName = id,
        IsService = false,
        IsCustomer = true,
    };

    [Fact]
    public void RegisterExtension_duplicate_throws()
    {
        var catalog = new ModuleCatalog(new[] { Nginx });
        catalog.RegisterExtension(Extension("my-tools"));

        var act = () => catalog.RegisterExtension(Extension("my-tools"));

        act.Should().Throw<DomainException>();
        // 重复被拒，首次注册保持原状。
        catalog.Resolve(new ModuleFlag("my-tools")).Should().NotBeNull();
    }

    [Fact]
    public void TryUnregisterExtension_removes_custom_module()
    {
        var catalog = new ModuleCatalog(new[] { Nginx });
        catalog.RegisterExtension(Extension("my-tools"));

        catalog.TryUnregisterExtension(new ModuleFlag("my-tools")).Should().BeTrue();

        catalog.Resolve(new ModuleFlag("my-tools")).Should().BeNull();
        catalog.All.Should().ContainSingle().Which.Flag.Name.Should().Be("nginx");
    }

    [Fact]
    public void TryUnregisterExtension_refuses_official_module()
    {
        var catalog = new ModuleCatalog(new[] { Nginx });

        catalog.TryUnregisterExtension(new ModuleFlag("nginx")).Should().BeFalse();

        catalog.Resolve(new ModuleFlag("nginx")).Should().NotBeNull();
    }

    [Fact]
    public void TryUnregisterExtension_unknown_returns_false()
    {
        var catalog = new ModuleCatalog(new[] { Nginx });

        catalog.TryUnregisterExtension(new ModuleFlag("nope")).Should().BeFalse();
        catalog.TryUnregisterExtension(default).Should().BeFalse();
    }

    [Fact]
    public void Unregister_then_register_again_with_same_flag_replaces_descriptor()
    {
        var catalog = new ModuleCatalog(new[] { Nginx });
        catalog.RegisterExtension(Extension("my-tools"));

        catalog.TryUnregisterExtension(new ModuleFlag("my-tools")).Should().BeTrue();
        catalog.RegisterExtension(Extension("my-tools") with { DisplayName = "renamed" });

        catalog.Resolve(new ModuleFlag("my-tools")).Should().NotBeNull();
        catalog.Resolve(new ModuleFlag("my-tools"))!.DisplayName.Should().Be("renamed");
    }

    [Fact]
    public void Custom_modules_stay_out_of_lifecycle_and_query_surfaces()
    {
        var catalog = new ModuleCatalog(new[] { Nginx });
        catalog.RegisterExtension(Extension("my-tools"));

        catalog.LifecycleFlags().Should().NotContain(f => f.Name == "my-tools");
        catalog.QueryableFlags().Should().NotContain(f => f.Name == "my-tools");
    }

    [Fact]
    public void LifecycleFlags_are_deterministic_regardless_of_insertion_order()
    {
        // 底层是并发字典，遍历顺序不确定；不排序则"同一份配置每次启动列表顺序都不同"
        // （截图实测：启动组列表一轮一个样，用户找不到刚勾的模块）。
        static ModuleDescriptor Service(string id, ModuleCategory category, int order) => new()
        {
            Flag = new ModuleFlag(id),
            Category = category,
            ImplementationType = id,
            DisplayName = id,
            IsService = true,
            Order = order,
        };

        var zeta = Service("zeta", ModuleCategory.WebServer, 20);
        var alpha = Service("alpha", ModuleCategory.WebServer, 20);
        var mysql = Service("mysql", ModuleCategory.DataBaseServer, 10);

        var first = new ModuleCatalog(new[] { zeta, alpha, mysql }).LifecycleFlags().Select(f => f.Name).ToArray();
        var second = new ModuleCatalog(new[] { mysql, zeta, alpha }).LifecycleFlags().Select(f => f.Name).ToArray();

        second.Should().Equal(first);
        // 分类枚举序优先（WebServer 在 DataBaseServer 之前），同分类内 Order 相同则按标识名。
        first.Should().Equal("alpha", "zeta", "mysql");
    }

    [Fact]
    public void QueryableFlags_are_ordered_the_same_way()
    {
        static ModuleDescriptor Any(string id, ModuleCategory category, bool service) => new()
        {
            Flag = new ModuleFlag(id),
            Category = category,
            ImplementationType = id,
            DisplayName = id,
            IsService = service,
        };

        var catalog = new ModuleCatalog(new[]
        {
            Any("zeta", ModuleCategory.WebServer, true),
            Any("git", ModuleCategory.Console, false),
            Any("alpha", ModuleCategory.WebServer, true),
        });

        catalog.QueryableFlags().Select(f => f.Name).Should().Equal("git", "alpha", "zeta");
    }
}
