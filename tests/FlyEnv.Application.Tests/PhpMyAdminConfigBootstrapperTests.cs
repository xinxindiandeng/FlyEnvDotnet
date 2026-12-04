using FlyEnv.Application.Sites;

namespace FlyEnv.Application.Tests;

/// <summary>
/// phpMyAdmin config.inc.php 生成测试（对齐上游：官方包缺 config.inc.php 时打不开）。
/// </summary>
public class PhpMyAdminConfigBootstrapperTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "flyenv-pma-" + Guid.NewGuid().ToString("N"));

    /// <summary>每个测试预备官方包布局（config.sample.inc.php）。</summary>
    public PhpMyAdminConfigBootstrapperTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "config.sample.inc.php"), "<?php // sample");
    }

    /// <summary>缺 config.inc.php → 生成最小配置（host/port/blowfish/VersionCheck）。</summary>
    [Fact(DisplayName = "缺 config.inc.php → 生成最小配置")]
    public void EnsureConfigFile_CreatesMinimalConfig()
    {
        PhpMyAdminConfigBootstrapper.EnsureConfigFile(_root).Should().BeTrue();

        var text = File.ReadAllText(Path.Combine(_root, "config.inc.php"));
        text.Should().Contain("$cfg['blowfish_secret'] = '");
        text.Should().Contain("$cfg['Servers'][$i]['host'] = '127.0.0.1';");
        text.Should().Contain("$cfg['Servers'][$i]['port'] = '3306';");
        text.Should().Contain("$cfg['VersionCheck'] = false;");
    }

    /// <summary>已有 config.inc.php → 不覆盖用户修改。</summary>
    [Fact(DisplayName = "已有 config.inc.php → 不覆盖")]
    public void EnsureConfigFile_Existing_NotOverwritten()
    {
        var path = Path.Combine(_root, "config.inc.php");
        File.WriteAllText(path, "<?php // user config");

        PhpMyAdminConfigBootstrapper.EnsureConfigFile(_root).Should().BeFalse();
        File.ReadAllText(path).Should().Be("<?php // user config");
    }

    /// <summary>非官方包布局（无样例）→ 不生成，避免往任意站点根写文件。</summary>
    [Fact(DisplayName = "无 config.sample.inc.php → 不生成")]
    public void EnsureConfigFile_NoSample_Noop()
    {
        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);

        PhpMyAdminConfigBootstrapper.EnsureConfigFile(other).Should().BeFalse();
        File.Exists(Path.Combine(other, "config.inc.php")).Should().BeFalse();
    }

    /// <summary>清理临时目录。</summary>
    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception) { /* 忽略清理异常 */ }
    }
}
