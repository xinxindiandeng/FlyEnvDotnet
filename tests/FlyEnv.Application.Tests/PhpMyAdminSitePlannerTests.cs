using System.IO;
using FlyEnv.Application.Sites;

namespace FlyEnv.Application.Tests;

/// <summary>
/// phpMyAdmin 建站计划器测试（纯函数，无 IO 之外依赖）。
///
/// 这些断言对应上游「MySQL 工具栏一键建站」隐含的约定：根目录=解压目录、类型=php、
/// 必须带 PHP 版本。任何一条放宽，用户点按钮后拿到的就是一个打不开的站点。
/// </summary>
public sealed class PhpMyAdminSitePlannerTests
{
    [Fact(DisplayName = "计划：已装目录 + PHP 版本 → php 类型站点，端口/域名原样带入")]
    public void Plan_WithInstalledDirAndPhp_BuildsPhpSite()
    {
        var dir = NewTempDir();
        try
        {
            var plan = PhpMyAdminSitePlanner.Plan(dir, "8.4.28", "pma.test", 8081);

            plan.Succeeded.Should().BeTrue();
            plan.Spec.Should().NotBeNull();
            plan.Spec!.Name.Should().Be("pma.test");
            plan.Spec.Root.Should().Be(dir);
            plan.Spec.Type.Should().Be("php", "phpMyAdmin 是 PHP 程序：类型写 static 就等于让 nginx 把 php 源文件当文本吐出去");
            plan.Spec.PhpVersion.Should().Be("8.4.28");
            plan.Spec.Port.Should().Be(8081);
            plan.Spec.SslPort.Should().Be(443);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact(DisplayName = "计划：未安装（目录不存在）→ 明确失败，不给半成品 Spec")]
    public void Plan_WithoutInstalledDir_Fails()
    {
        var missing = Path.Combine(Path.GetTempPath(), "pma-missing-" + Guid.NewGuid().ToString("N"));

        var plan = PhpMyAdminSitePlanner.Plan(missing, "8.4.28", "pma.test", 80);

        plan.Succeeded.Should().BeFalse();
        plan.Spec.Should().BeNull();
        plan.ErrorCode.Should().Be("app.pma.notInstalled");
        plan.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact(DisplayName = "计划：未选 PHP 版本 → 失败（没有 php-cgi 的站点打开就是下载 php 源文件）")]
    public void Plan_WithoutPhpVersion_Fails()
    {
        var dir = NewTempDir();
        try
        {
            var plan = PhpMyAdminSitePlanner.Plan(dir, null, "pma.test", 80);

            plan.Succeeded.Should().BeFalse();
            plan.ErrorCode.Should().Be("app.pma.phpRequired");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory(DisplayName = "计划：非法域名（含空格/路径穿越/换行）一律拒绝")]
    [InlineData("pma test")]
    [InlineData("../pma")]
    [InlineData("a.test\nlisten 81;")]
    [InlineData("")]
    public void Plan_InvalidDomain_Fails(string domain)
    {
        var dir = NewTempDir();
        try
        {
            var plan = PhpMyAdminSitePlanner.Plan(dir, "8.4.28", domain, 80);

            plan.Succeeded.Should().BeFalse();
            plan.ErrorCode.Should().Be("app.site.invalidName");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory(DisplayName = "计划：端口越界回落默认 80（不让 0/负值/65536 写进 conf）")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(70000)]
    public void Plan_OutOfRangePort_FallsBackToDefault(int port)
    {
        var dir = NewTempDir();
        try
        {
            var plan = PhpMyAdminSitePlanner.Plan(dir, "8.4.28", "pma.test", port);

            plan.Succeeded.Should().BeTrue();
            plan.Spec!.Port.Should().Be(PhpMyAdminSitePlanner.DefaultPort);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact(DisplayName = "计划：域名两端空白被裁掉（用户复制粘贴常见）")]
    public void Plan_TrimsDomainWhitespace()
    {
        var dir = NewTempDir();
        try
        {
            var plan = PhpMyAdminSitePlanner.Plan(dir, "8.4.28", "  pma.test  ", 80);

            plan.Succeeded.Should().BeTrue();
            plan.Spec!.Name.Should().Be("pma.test");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pma-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
