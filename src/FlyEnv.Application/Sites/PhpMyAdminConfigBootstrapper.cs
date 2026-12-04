using System.Security.Cryptography;
using System.Text;

namespace FlyEnv.Application.Sites;

/// <summary>
/// phpMyAdmin 配置引导（对齐上游 FlyEnv 的 Host/Task.ts 做法）。
///
/// 存在理由：官方包只带 config.sample.inc.php，缺 config.inc.php 时 phpMyAdmin 5.x
/// 直接提示配置缺失——表现为“装好了却打不开”。首次建站前生成一份最小可用配置：
/// cookie 登录 + 连本机 MySQL + 关闭版本检查（避免不必要的外联）。
/// </summary>
public static class PhpMyAdminConfigBootstrapper
{
    /// <summary>默认 MySQL 端口（phpMyAdmin 连的是数据库端口，不是站点端口）。</summary>
    public const int DefaultDbPort = 3306;

    /// <summary>
    /// 首次生成 config.inc.php；已存在则不覆盖（沿用用户修改）。
    /// </summary>
    /// <param name="root">phpMyAdmin 解压目录（也是站点根目录）。</param>
    /// <param name="dbPort">MySQL 端口。</param>
    /// <returns>true=本次生成；false=已存在或不是官方包布局。</returns>
    public static bool EnsureConfigFile(string root, int dbPort = DefaultDbPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var target = Path.Combine(root, "config.inc.php");
        if (File.Exists(target))
            return false;

        // 只认官方包布局：没有样例就不猜目录，避免往任意站点根写 PHP 文件。
        if (!File.Exists(Path.Combine(root, "config.sample.inc.php")))
            return false;

        File.WriteAllText(target, Build(dbPort), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return true;
    }

    // 生成最小可用配置；blowfish_secret 取随机 32 位十六进制（官方要求非空且足够长）。
    private static string Build(int dbPort)
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        return $"""
<?php
/**
 * FlyEnv 生成的 phpMyAdmin 配置（首次建站时创建；可自行修改，后续不会被覆盖）。
 */
$cfg['blowfish_secret'] = '{secret}';
$i = 0;
$i++;
$cfg['Servers'][$i]['auth_type'] = 'cookie';
$cfg['Servers'][$i]['host'] = '127.0.0.1';
$cfg['Servers'][$i]['port'] = '{dbPort}';
$cfg['Servers'][$i]['compress'] = false;
$cfg['Servers'][$i]['AllowNoPassword'] = false;
$cfg['VersionCheck'] = false;
""";
    }
}
