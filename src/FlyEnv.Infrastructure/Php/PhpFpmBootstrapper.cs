namespace FlyEnv.Infrastructure.Php;

/// <summary>
/// PHP-FPM 的 php-fpm.conf 首次生成（非 Windows）。
///
/// 官方 Linux PHP/FPM 包只带二进制与样例，不带可用的 php-fpm.conf；直接
/// <c>php-fpm --nodaemonize</c> 会以 "No pool defined" 退出。这里生成一个最小可用配置：
/// 只监听 127.0.0.1、前台运行、日志/pid 落在安装根内，不写任何需要 root 的路径。
/// </summary>
public static class PhpFpmBootstrapper
{
    /// <summary>
    /// 确保 <c>{installRoot}/etc/php-fpm.conf</c> 存在并返回其路径。
    /// 已存在时原样返回（用户可能改过 pool 数量/监听地址）。
    /// </summary>
    /// <param name="installRoot">PHP 安装根（{root}）。</param>
    /// <param name="port">FastCGI 监听端口（与档案 ports 一致）。</param>
    /// <returns>配置文件绝对路径。</returns>
    public static string EnsureConfig(string installRoot, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        var etc = Path.Combine(installRoot, "etc");
        var logs = Path.Combine(installRoot, "var", "log");
        var run = Path.Combine(installRoot, "var", "run");
        Directory.CreateDirectory(etc);
        Directory.CreateDirectory(logs);
        Directory.CreateDirectory(run);

        var configPath = Path.Combine(etc, "php-fpm.conf");
        if (File.Exists(configPath))
            return configPath;

        // 路径用正斜杠：php-fpm.conf 的值不做 shell 转义，Windows 反斜杠会被当转义符。
        // 这里只用于 Linux/macOS，但仍统一写法便于跨平台调试。
        static string Slash(string value) => value.Replace('\\', '/');

        var pid = Slash(Path.Combine(run, "php-fpm.pid"));
        var errorLog = Slash(Path.Combine(logs, "php-fpm.log"));

        var content =
            $"""
            [global]
            pid = {pid}
            error_log = {errorLog}
            daemonize = no

            [www]
            listen = 127.0.0.1:{port}
            listen.allowed_clients = 127.0.0.1

            ; 开发机上的小站点足够；用户可自行调大。
            pm = dynamic
            pm.max_children = 5
            pm.start_servers = 2
            pm.min_spare_servers = 1
            pm.max_spare_servers = 3

            catch_workers_output = yes
            """ + Environment.NewLine;

        File.WriteAllText(configPath, content);
        return configPath;
    }
}
