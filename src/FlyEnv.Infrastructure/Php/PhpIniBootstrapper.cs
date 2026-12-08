using System.Globalization;
using System.Text;

namespace FlyEnv.Infrastructure.Php;

/// <summary>
/// PHP 的 php.ini 首次生成（对齐上游 FlyEnv 的 <c>getIniPath</c> 做法）。
///
/// 存在理由：PHP 官方 Windows 包**只带 php.ini-development / php.ini-production 两份样例，
/// 不带 php.ini**。没有 php.ini 时 php-cgi 仍能启动，但扩展目录为空 —— mysqli/pdo_mysql 全部不可用，
/// 于是 phpMyAdmin 一连数据库就报「mysqli 扩展未加载」，而现象看起来像 phpMyAdmin 坏了。
///
/// 做法：以 php.ini-development 为底（开发工具场景，错误提示更全），
/// 取消 extension_dir 注释，然后**只为 ext/ 目录里真实存在的 DLL** 追加 extension 行 ——
/// 不写死清单的好处是不同 PHP 版本裁剪掉的扩展不会变成「启动即报 unable to load」。
/// </summary>
public static class PhpIniBootstrapper
{
    // 扩展清单（DLL 名 → 装载方式）。opcache/xdebug 必须用 zend_extension，写成 extension 会报错。
    private static readonly (string Dll, bool Zend)[] KnownExtensions =
    [
        ("php_mysqli.dll", false),
        ("php_pdo_mysql.dll", false),
        ("php_pdo_sqlite.dll", false),
        ("php_sqlite3.dll", false),
        ("php_mbstring.dll", false),
        ("php_openssl.dll", false),
        ("php_curl.dll", false),
        ("php_fileinfo.dll", false),
        ("php_zip.dll", false),
        ("php_gd.dll", false),
        ("php_exif.dll", false),
        ("php_intl.dll", false),
        ("php_sodium.dll", false),
        ("php_bcmath.dll", false),
        ("php_sockets.dll", false),
        ("php_soap.dll", false),
        ("php_pdo_pgsql.dll", false),
        ("php_redis.dll", false),
        ("php_mongodb.dll", false),
        ("php_opcache.dll", true),
    ];

    /// <summary>
    /// 确保 <c>{installRoot}/php.ini</c> 存在。
    /// </summary>
    /// <param name="installRoot">PHP 安装根（{root}）。</param>
    /// <returns>true=本次新建；false=已存在（未改动用户配置）。</returns>
    public static bool EnsureIni(string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        var iniPath = Path.Combine(installRoot, "php.ini");
        if (File.Exists(iniPath))
            return false; // 已有配置：绝不覆盖（用户可能改过 memory_limit 等）。

        // 优先 development（错误提示全），退化到 production，两者都没有则不生成。
        var template = new[] { "php.ini-development", "php.ini-production" }
            .Select(name => Path.Combine(installRoot, name))
            .FirstOrDefault(File.Exists);
        if (template is null)
            return false;

        var content = new StringBuilder(File.ReadAllText(template));

        // 扩展目录：样例里是 `;extension_dir = "ext"`，不取消注释则所有 extension 行都找不到 DLL。
        content.Replace(";extension_dir = \"ext\"", "extension_dir = \"ext\"");
        // 少数版本写成带盘符的绝对路径；一并归一为相对 ext（安装根随版本切换而变）。
        content.Replace(";extension_dir = \"./ext\"", "extension_dir = \"ext\"");

        var extDir = Path.Combine(installRoot, "ext");
        if (Directory.Exists(extDir))
        {
            content.AppendLine();
            content.AppendLine("[FlyEnv]");
            content.AppendLine("; 以下扩展由 FlyEnv 按 ext/ 目录实际存在的 DLL 自动启用（首次生成时写入一次）");
            foreach (var (dll, zend) in KnownExtensions)
            {
                if (!File.Exists(Path.Combine(extDir, dll)))
                    continue;
                content.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{(zend ? "zend_extension" : "extension")}={dll}"));
            }

            // opcache 的 opcode 放在共享内存里；Windows 上这块内存可能因为 ASLR 拿不到，
            // 拿不到时 PHP 8.6 直接 Fatal Error 退出整个进程（实测：
            // "Fatal Error Opcode handlers are unusable due to ASLR.
            //  Please setup opcache.file_cache and opcache.file_cache_fallback directives"）。
            // 现象是 `service start php` 报「启动后立即退出」——看着像 PHP 装坏了，其实是缓存策略。
            // file_cache 让它退化为文件缓存，fallback=1 保证连文件缓存也不可用时**只是关掉 opcache**，
            // 而不是把 PHP 打死。
            if (File.Exists(Path.Combine(extDir, "php_opcache.dll")))
            {
                Directory.CreateDirectory(Path.Combine(installRoot, "tmp", "opcache"));
                content.AppendLine();
                content.AppendLine("; Windows 上 opcache 的共享内存可能被 ASLR 限制，拿不到就 Fatal Error 退出。");
                content.AppendLine("; 相对路径以 php-cgi 的工作目录（安装根）为基准；fallback=1 保证失败时只是关掉 opcache。");
                content.AppendLine("opcache.file_cache=\"./tmp/opcache\"");
                content.AppendLine("opcache.file_cache_fallback=1");
            }
        }

        File.WriteAllText(iniPath, content.ToString());
        return true;
    }
}
