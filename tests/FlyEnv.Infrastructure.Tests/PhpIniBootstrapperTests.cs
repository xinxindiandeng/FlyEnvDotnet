using System;
using System.IO;
using FluentAssertions;
using FlyEnv.Infrastructure.Php;
using Xunit;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// php.ini 首次生成契约。
/// 重点不是"文件生成了"，而是**生成出来的配置能让 php-cgi 在这台机器上真的活下来**：
/// 少一行 extension 是功能缺失（mysqli 不可用 → phpMyAdmin 连不上库），
/// 多一行/错一行是启动即死（opcache 拿不到共享内存 → Fatal Error 退出）。
/// </summary>
public sealed class PhpIniBootstrapperTests : IDisposable
{
    private readonly string _root;

    /// <summary>造一个临时安装根（含 php.ini-development 与 ext/ 里的假 DLL）。</summary>
    public PhpIniBootstrapperTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "flyenv-phpini-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "ext"));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 句柄晚释放：残留无害（临时目录），不掩盖断言失败。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    [Fact(DisplayName = "无 php.ini → 以 development 为底生成，并启用 ext/ 里真实存在的扩展")]
    public void EnsureIni_Fresh_GeneratesFromDevelopment()
    {
        File.WriteAllText(Path.Combine(_root, "php.ini-development"), "; sample\n;extension_dir = \"ext\"\n");
        TouchExtension("php_mysqli.dll");

        var created = PhpIniBootstrapper.EnsureIni(_root);

        created.Should().BeTrue();
        var ini = File.ReadAllText(Path.Combine(_root, "php.ini"));
        ini.Should().Contain("extension_dir = \"ext\"", "样例里这行是注释掉的，不打开就找不到 DLL");
        ini.Should().Contain("extension=php_mysqli.dll");
        ini.Should().NotContain("extension=php_curl.dll", "ext/ 里没有的扩展不能写进去（会变成 unable to load）");
    }

    [Fact(DisplayName = "exist php.ini → 绝不覆盖用户配置")]
    public void EnsureIni_Existing_IsNotOverwritten()
    {
        File.WriteAllText(Path.Combine(_root, "php.ini-development"), "; sample\n");
        var iniPath = Path.Combine(_root, "php.ini");
        File.WriteAllText(iniPath, "; user tuned\nmemory_limit=512M\n");

        var created = PhpIniBootstrapper.EnsureIni(_root);

        created.Should().BeFalse();
        File.ReadAllText(iniPath).Should().Be("; user tuned\nmemory_limit=512M\n");
    }

    [Fact(DisplayName = "ext/ 有 opcache → 配好 file_cache 与 fallback，避免 ASLR 下 Fatal Error 退出")]
    public void EnsureIni_WithOpcache_ConfiguresFileCacheFallback()
    {
        // 实测（PHP 8.6 / windows-latest）：只写 zend_extension=php_opcache.dll 时，
        // 拿不到共享内存的机器上 php-cgi 直接 Fatal Error 退出，
        // 表现为 `service start php` 报「启动后立即退出」——看着像包坏了，其实是缓存策略。
        File.WriteAllText(Path.Combine(_root, "php.ini-development"), "; sample\n");
        TouchExtension("php_opcache.dll");

        PhpIniBootstrapper.EnsureIni(_root).Should().BeTrue();

        var ini = File.ReadAllText(Path.Combine(_root, "php.ini"));
        ini.Should().Contain("zend_extension=php_opcache.dll", "opcache 必须按 zend_extension 装载");
        ini.Should().Contain("opcache.file_cache=\"./tmp/opcache\"");
        ini.Should().Contain("opcache.file_cache_fallback=1", "连文件缓存都不可用时应当只是关掉 opcache，而不是打死 PHP");
        Directory.Exists(Path.Combine(_root, "tmp", "opcache")).Should().BeTrue(
            "file_cache 目录必须预先存在，否则 opcache 的 file cache 无法启用");
    }

    [Fact(DisplayName = "ext/ 没有 opcache → 不写 opcache 指令（不同版本裁剪不同）")]
    public void EnsureIni_WithoutOpcache_WritesNoOpcacheDirectives()
    {
        File.WriteAllText(Path.Combine(_root, "php.ini-development"), "; sample\n");
        TouchExtension("php_mysqli.dll");

        PhpIniBootstrapper.EnsureIni(_root).Should().BeTrue();

        var ini = File.ReadAllText(Path.Combine(_root, "php.ini"));
        ini.Should().NotContain("opcache.file_cache", "没有 opcache 时这些指令毫无意义");
    }

    // 造一个 0 字节的假 DLL：生成器只看「文件存在与否」，不读内容。
    private void TouchExtension(string dllName)
        => File.WriteAllBytes(Path.Combine(_root, "ext", dllName), Array.Empty<byte>());
}
