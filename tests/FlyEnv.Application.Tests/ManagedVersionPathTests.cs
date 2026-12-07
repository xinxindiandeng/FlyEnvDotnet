using FluentAssertions;
using FlyEnv.Application.Packages;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 托管版本目录的边界判据（卸载前唯一的删除闸门）。
/// <para>
/// 为什么值得逐条钉：这是**递归删除**前的最后一道校验，判错的代价是不可逆的数据丢失
/// （删到用户别的目录）。而且它的失败模式在正常使用中完全看不见——只有真出事那天才知道，
/// 所以每条判据都必须有自己的用例，不能靠"看起来对"。
/// </para>
/// </summary>
public sealed class ManagedVersionPathTests
{
    private static string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "mvp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact(DisplayName = "边界：共享前缀的兄弟目录不算子目录（app-other 不属于 app）")]
    public void IsStrictDescendant_RejectsSiblingWithSharedPrefix()
    {
        var root = Path.Combine(Path.GetTempPath(), "mvp");
        // 纯字符串前缀比较会把这个判成子目录——这条用例就是防那种写法的。
        ManagedVersionPath.IsStrictDescendant(Path.Combine(root, "app"), Path.Combine(root, "app-other"))
            .Should().BeFalse();
    }

    [Fact(DisplayName = "边界：根目录本身不算子目录（删它等于删掉所有模块）")]
    public void IsStrictDescendant_RejectsRootItself()
    {
        var root = Path.Combine(Path.GetTempPath(), "mvp", "modules");

        ManagedVersionPath.IsStrictDescendant(root, root).Should().BeFalse();
        // 带尾分隔符的同一路径也要归一成"根本身"，不能因为多一个 '\' 就放行。
        ManagedVersionPath.IsStrictDescendant(root, root + Path.DirectorySeparatorChar).Should().BeFalse();
    }

    [Fact(DisplayName = "边界：正常子目录通过")]
    public void IsStrictDescendant_AcceptsNestedChild()
    {
        var root = Path.Combine(Path.GetTempPath(), "mvp", "modules");

        ManagedVersionPath
            .IsStrictDescendant(root, Path.Combine(root, "nginx", "1.27.0"))
            .Should().BeTrue();
    }

    [Fact(DisplayName = "边界：.. 逃逸出根目录不算子目录")]
    public void IsStrictDescendant_RejectsParentEscape()
    {
        var root = Path.Combine(Path.GetTempPath(), "mvp", "modules");

        ManagedVersionPath.IsStrictDescendant(root, Path.Combine(root, "..", "outside"))
            .Should().BeFalse();
    }

    [Fact(DisplayName = "边界：空路径一律不托管（缺参数不能被当成根目录）")]
    public void IsStrictDescendant_RejectsEmptyInput()
    {
        var root = Path.Combine(Path.GetTempPath(), "mvp");

        ManagedVersionPath.IsStrictDescendant(string.Empty, root).Should().BeFalse();
        ManagedVersionPath.IsStrictDescendant(root, string.Empty).Should().BeFalse();
        ManagedVersionPath.IsStrictDescendant("  ", root).Should().BeFalse();
    }

    [Fact(DisplayName = "托管判定：真实子目录可删")]
    public void IsManaged_AcceptsExistingChild()
    {
        var root = TempRoot();
        try
        {
            var target = Path.Combine(root, "nginx", "1.27.0");
            Directory.CreateDirectory(target);

            ManagedVersionPath.IsManaged(root, target, out var reason).Should().BeTrue();
            reason.Should().BeEmpty("通过时不该留下原因文本");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "托管判定：目录不存在则拒绝（校验与删除之间可能已被替换）")]
    public void IsManaged_RejectsMissingDirectory()
    {
        var root = TempRoot();
        try
        {
            ManagedVersionPath.IsManaged(root, Path.Combine(root, "ghost", "1.0.0"), out var reason)
                .Should().BeFalse();
            reason.Should().Be("directory missing");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "托管判定：根目录本身拒绝")]
    public void IsManaged_RejectsRootItself()
    {
        var root = TempRoot();
        try
        {
            ManagedVersionPath.IsManaged(root, root, out var reason).Should().BeFalse();
            reason.Should().Be("not a strict descendant of modules root");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "托管判定：路径链上有符号链接/junction 就拒绝（否则递归删除会顺着链接删到别处）")]
    public void IsManaged_RejectsSymbolicLinkInPath()
    {
        var root = TempRoot();
        var outside = TempRoot();
        try
        {
            var moduleDir = Path.Combine(root, "nginx");
            Directory.CreateDirectory(moduleDir);
            // 中间层是指向别处的链接：modules/nginx/1.27.0 表面在托管根下，实际落在 outside。
            var link = Path.Combine(moduleDir, "1.27.0");
            Directory.CreateSymbolicLink(link, outside);

            ManagedVersionPath.IsManaged(root, link, out var reason).Should().BeFalse();
            reason.Should().Be("symbolic link or junction in path");
        }
        finally
        {
            // 链接本身要单独删：递归删根目录不会跟随链接，但会留下它自己。
            var link = Path.Combine(root, "nginx", "1.27.0");
            if (Directory.Exists(link))
                Directory.Delete(link);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
            if (Directory.Exists(outside))
                Directory.Delete(outside, recursive: true);
        }
    }
}
