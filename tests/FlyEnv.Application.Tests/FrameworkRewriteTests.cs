using FlyEnv.Application.Sites;
using FlyEnv.Core.Sites;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 框架自动识别 + 伪静态自动填充（对照上游 autoFillNginxRewrite）。
/// 判据全部落在文件系统上，故每条用例都建真实目录。
/// </summary>
public sealed class FrameworkRewriteTests : IDisposable
{
    private readonly string _root;

    public FrameworkRewriteTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "flyenv-fw-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    /// <summary>WordPress：三个特征目录齐了才认（只靠 wp-admin 一个目录太容易误判）。</summary>
    [Fact(DisplayName = "WordPress 布局 → try_files + wp-admin 跳转，根目录不动")]
    public void Detect_WordPress_FillsRewriteOnly()
    {
        foreach (var d in new[] { "wp-admin", "wp-content", "wp-includes" })
            Directory.CreateDirectory(Path.Combine(_root, d));

        var site = FrameworkRewrite.Apply(Spec(_root));

        site.Rewrite.Should().Contain("location /").And.Contain("try_files $uri $uri/ /index.php?$args;");
        site.Rewrite.Should().Contain("rewrite /wp-admin$ $scheme://$host$uri/ permanent;");
        site.Root.Should().Be(_root, "WordPress 的入口就在根目录，没有子目录可收");
    }

    /// <summary>只有 wp-admin、缺另外两个目录 → 不认（避免把普通站点误配成 WP 规则）。</summary>
    [Fact(DisplayName = "只有 wp-admin → 不识别")]
    public void Detect_PartialWordPress_NotMatched()
    {
        Directory.CreateDirectory(Path.Combine(_root, "wp-admin"));

        FrameworkRewrite.Apply(Spec(_root)).Rewrite.Should().BeEmpty();
    }

    /// <summary>Laravel：有 vendor/laravel 且 public/index.php 真的在，才把根收到 public。</summary>
    [Fact(DisplayName = "Laravel 布局 → 根收到 public + try_files")]
    public void Detect_Laravel_ShiftsRootToPublic()
    {
        Directory.CreateDirectory(Path.Combine(_root, "vendor", "laravel"));
        Directory.CreateDirectory(Path.Combine(_root, "public"));
        File.WriteAllText(Path.Combine(_root, "public", "index.php"), "<?php");

        var site = FrameworkRewrite.Apply(Spec(_root));

        site.Root.Should().Be(Path.Combine(_root, "public"));
        site.Rewrite.Should().Contain("/index.php$is_args$query_string;");
    }

    /// <summary>
    /// 只有 vendor/laravel、没有 public/index.php → 填规则但**不改根**。
    /// 只凭目录名改根会把站点指向空目录，比不改更难解释。
    /// </summary>
    [Fact(DisplayName = "Laravel 缺 public/index.php → 只填规则不改根")]
    public void Detect_LaravelWithoutEntry_KeepsRoot()
    {
        Directory.CreateDirectory(Path.Combine(_root, "vendor", "laravel"));
        Directory.CreateDirectory(Path.Combine(_root, "public"));

        var site = FrameworkRewrite.Apply(Spec(_root));

        site.Root.Should().Be(_root);
        site.Rewrite.Should().Contain("try_files");
    }

    /// <summary>用户已经填了 public 子目录 → 不能再拼一层 public/public。</summary>
    [Fact(DisplayName = "根已是 public → 不重复拼子目录")]
    public void Detect_LaravelRootAlreadyPublic_NoDoubleJoin()
    {
        var publicDir = Path.Combine(_root, "public");
        Directory.CreateDirectory(Path.Combine(publicDir, "vendor", "laravel"));
        File.WriteAllText(Path.Combine(publicDir, "index.php"), "<?php");

        var site = FrameworkRewrite.Apply(Spec(publicDir));

        site.Root.Should().Be(publicDir);
        site.Rewrite.Should().Contain("try_files");
    }

    /// <summary>用户显式给了 rewrite → 一个字都不改（他显然知道自己在做什么）。</summary>
    [Fact(DisplayName = "已有 rewrite → 完全不动")]
    public void Apply_ExistingRewrite_Untouched()
    {
        Directory.CreateDirectory(Path.Combine(_root, "vendor", "laravel"));
        Directory.CreateDirectory(Path.Combine(_root, "public"));
        File.WriteAllText(Path.Combine(_root, "public", "index.php"), "<?php");

        var original = Spec(_root) with { Rewrite = "location = /health { return 200; }" };
        var site = FrameworkRewrite.Apply(original);

        site.Rewrite.Should().Be("location = /health { return 200; }");
        site.Root.Should().Be(_root, "已有 rewrite 说明用户已接管，根目录也不该被改");
    }

    /// <summary>普通目录（无框架特征）→ 原样返回，不塞任何默认规则。</summary>
    [Fact(DisplayName = "普通目录 → 不识别、不改动")]
    public void Detect_PlainDirectory_NoChange()
    {
        File.WriteAllText(Path.Combine(_root, "index.html"), "<h1>hi</h1>");

        var site = FrameworkRewrite.Apply(Spec(_root));

        site.Rewrite.Should().BeEmpty();
        site.Root.Should().Be(_root);
    }

    /// <summary>根目录不存在 → 不识别（不抛异常，交给协调器的 rootMissing 去报）。</summary>
    [Fact(DisplayName = "根目录不存在 → 不识别")]
    public void Detect_MissingRoot_ReturnsNull()
    {
        FrameworkRewrite.Detect(Path.Combine(_root, "ghost")).Should().BeNull();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception) { /* 忽略清理异常 */ }
    }

    private static SiteSpec Spec(string root) => new() { Name = "fw.test", Root = root, Port = 80 };
}
