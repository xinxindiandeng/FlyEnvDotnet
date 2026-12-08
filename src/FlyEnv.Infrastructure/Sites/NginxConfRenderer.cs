using System.Text;
using FlyEnv.Core.Sites;

namespace FlyEnv.Infrastructure.Sites;

/// <summary>
/// nginx 站点 server 块渲染器（开发文档 M 层 / A15 步骤④）。
/// 输出 vhost conf：server_name/root/index + 可选 ssl 监听 + 可选 php-fpm 转发 + 反代 location + rewrite include。
/// ponytail: 仅 nginx（P3 验收范围）；Apache/Caddy 渲染器按需追加，渲染函数保持纯函数便于单测。
/// </summary>
public static class NginxConfRenderer
{
    /// <summary>
    /// 渲染站点 vhost conf 全文。
    /// </summary>
    /// <param name="site">站点规格。</param>
    /// <param name="rewritePath">
    /// rewrite include 的**绝对**文件路径（null=退化为相对写法，仅供纯函数单测）。
    /// 必须传绝对路径：nginx 解析相对 include 时以自身 prefix（安装根）为基准，
    /// 而 rewrite 文件落在运行目录的 vhost/rewrite-conf 下，相对写法会让
    /// <c>nginx -t</c> 报「open() …/rewrite-conf/x.conf failed (2: No such file or directory)」。
    /// </param>
    /// <param name="logDir">
    /// 站点日志目录的**绝对**路径（null=不写日志行，仅供纯函数单测）。
    /// 与 rewritePath 同理必须绝对：nginx 的相对路径以自身 prefix 为基准。
    /// 该目录必须已存在——日志目录不存在时 nginx 直接拒绝启动（不是警告）。
    /// </param>
    public static string Render(SiteSpec site, string? rewritePath = null, string? logDir = null)
    {
        var sb = new StringBuilder(512);

        // SSL 站点：双 server 块（80 跳转 301 + 443 服务）——非 SSL 单块。
        if (site.Ssl.UseSsl)
        {
            AppendRedirectBlock(sb, site);
            AppendServerBlock(sb, site, ssl: true, rewritePath, logDir);
        }
        else
        {
            AppendServerBlock(sb, site, ssl: false, rewritePath, logDir);
        }

        return sb.ToString();
    }

    /// <summary>
    /// 渲染 rewrite include 文件内容（伪静态规则原样写入）。
    /// </summary>
    public static string RenderRewrite(SiteSpec site) => site.Rewrite;

    // ---- 块渲染 ----

    // 80 → 443 跳转块（SSL 站点）。
    private static void AppendRedirectBlock(StringBuilder sb, SiteSpec site)
    {
        sb.AppendLine("server");
        sb.AppendLine("{");
        sb.AppendLine($"    listen {site.Port};");
        // ponytail: 同时监听 IPv6。nginx 的 `listen 80` 只绑 0.0.0.0，[::1] 会连接被拒；
        // 若目标机禁用 IPv6 导致 bind 失败，可删掉这一行（升级路径：按平台探测后渲染）。
        sb.AppendLine($"    listen [::]:{site.Port};");
        sb.AppendLine($"    server_name {ServerNames(site)};");
        sb.AppendLine($"    return 301 https://$host:{site.SslPort}$request_uri;");
        sb.AppendLine("}");
        sb.AppendLine();
    }

    // 主 server 块（ssl=true 时启用 443 监听 + 证书行）。
    private static void AppendServerBlock(
        StringBuilder sb, SiteSpec site, bool ssl, string? rewritePath, string? logDir)
    {
        var port = ssl ? site.SslPort : site.Port;
        sb.AppendLine("server");
        sb.AppendLine("{");
        sb.AppendLine($"    listen {port}{(ssl ? " ssl" : string.Empty)};");
        // 同上：IPv4 + IPv6 双栈监听（[::1] 走这条）。
        sb.AppendLine($"    listen [::]:{port}{(ssl ? " ssl" : string.Empty)};");
        sb.AppendLine($"    server_name {ServerNames(site)};");

        // 证书（ssl 块）：路径写入 conf，签发文件由 CertificateService 落盘。
        if (ssl)
        {
            sb.AppendLine($"    ssl_certificate     \"{ToUnixPath(site.Ssl.Cert)}\";");
            sb.AppendLine($"    ssl_certificate_key \"{ToUnixPath(site.Ssl.Key)}\";");
        }

        sb.AppendLine("    index index.php index.html index.htm default.php default.htm default.html;");
        sb.AppendLine($"    root \"{ToUnixPath(site.Root)}\";");
        sb.AppendLine();

        // 拦版本库/环境文件（对照上游 nginx.vhost 模板，2026-12-08）。
        // 站点根目录通常就是代码仓库：`.git/config` 里有远端地址与访问令牌，`.env` 里有数据库口令，
        // 默认状态下 nginx 会把它们当普通文件原样吐出去（本机 80 端口对局域网也是开着的）。
        // 正则 location 按书写顺序匹配，这条必须排在 php 转发之前——否则 `/.git/x.php` 会先落进 fastcgi。
        // 与上游的差异：上游还拦了 LICENSE / README.md，这里刻意不拦——文档站把它们当正文是合理的。
        sb.AppendLine("    # 拦版本库与环境文件：站点根目录常是代码仓库，.git/config 与 .env 会泄漏凭据");
        sb.AppendLine("    location ~ ^/(\\.git|\\.svn|\\.hg|\\.env|\\.htaccess|\\.user\\.ini|\\.project)(/|$) {");
        sb.AppendLine("        return 404;");
        sb.AppendLine("    }");
        sb.AppendLine();
        // ACME http-01 校验目录：签发/续期证书时校验方要能取到 /.well-known/acme-challenge/*。
        // 它本身是点目录，单独放行一句是为了让意图可读，也避免以后加"拦一切点目录"时把它一起拦掉。
        sb.AppendLine("    # 证书校验目录（ACME http-01）必须可访问");
        sb.AppendLine("    location ~ ^/\\.well-known/ {");
        sb.AppendLine("        allow all;");
        sb.AppendLine("    }");
        sb.AppendLine();

        // php-fpm 转发（开发文档 A15：phpVersion → enable-php conf；此处内联 fastcgi 块，免外部 include 依赖）。
        // 类型是 php 也要转发：UI 站点表单只有类型没有版本，只看 PhpVersion 会让源码被当静态文件下载。
        if (!string.IsNullOrEmpty(site.PhpVersion)
            || string.Equals(site.Type, "php", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("    # php-fpm");
            sb.AppendLine("    location ~ [^/]\\.php(/|$) {");
            sb.AppendLine("        fastcgi_pass 127.0.0.1:9000;");
            sb.AppendLine("        fastcgi_index index.php;");
            sb.AppendLine("        fastcgi_param SCRIPT_FILENAME $document_root$fastcgi_script_name;");
            sb.AppendLine("        include fastcgi_params;");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        // 静态资源缓存（对照上游模板）：图片 30 天、样式脚本 12 小时。
        // `access_log off` 也是上游的选择：这类请求量最大，记进日志只会把真正要看的请求淹掉。
        // 不写 `error_log off`——那不是 nginx 的合法取值（会被当成名为 "off" 的日志文件）。
        sb.AppendLine("    # 静态资源缓存");
        sb.AppendLine("    location ~* \\.(gif|jpg|jpeg|png|bmp|webp|svg|ico|swf)$ {");
        sb.AppendLine("        expires 30d;");
        sb.AppendLine("        access_log off;");
        sb.AppendLine("    }");
        sb.AppendLine("    location ~* \\.(js|css)$ {");
        sb.AppendLine("        expires 12h;");
        sb.AppendLine("        access_log off;");
        sb.AppendLine("    }");
        sb.AppendLine();

        // 反向代理（A15 / 验收清单反代项）：location ^~ {path} → proxy_pass {url}。
        foreach (var rp in site.ReverseProxy)
        {
            sb.AppendLine($"    location ^~ {rp.Path} {{");
            sb.AppendLine($"        proxy_pass {rp.Url};");
            sb.AppendLine("        proxy_set_header Host $http_host;");
            sb.AppendLine("        proxy_set_header X-Real-IP $remote_addr;");
            sb.AppendLine("        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;");
            sb.AppendLine("        proxy_set_header X-Forwarded-Proto $scheme;");
            sb.AppendLine("        proxy_http_version 1.1;");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        // rewrite include（有内容时；文件由协调器落盘到 {vhost}/rewrite-conf/{name}.conf）。
        // 路径必须是绝对的——见 Render 的 rewritePath 参数说明。
        if (!string.IsNullOrWhiteSpace(site.Rewrite))
        {
            var target = string.IsNullOrWhiteSpace(rewritePath)
                ? $"rewrite-conf/{site.Name}.conf"
                : ToUnixPath(rewritePath);
            sb.AppendLine($"    include \"{target}\";");
        }

        // 站点独立日志（对照上游 nginx.vhost 的 access_log/error_log，2026-12-08）：
        // 不写这两行时，所有站点的请求都混在 nginx 全局日志里——按站点排查 502/404、
        // 或者回答“这个域名最近有人访问吗”，都无从下手。
        // 只写在服务块：80 跳转块的记录量小，且它与服务块共用同一份日志会打乱时序。
        if (!string.IsNullOrWhiteSpace(logDir))
        {
            sb.AppendLine($"    access_log \"{ToUnixPath(Path.Combine(logDir, site.Name + ".log"))}\";");
            sb.AppendLine($"    error_log  \"{ToUnixPath(Path.Combine(logDir, site.Name + ".error.log"))}\";");
        }

        sb.AppendLine("}");
    }

    // server_name：主域名 + 别名。
    // 校验在渲染处再做一次（纵深防御）：本方法把站点名直接拼进 nginx 指令，
    // 若名字含换行或分号即可注入任意指令，因此非法名必须抛错而不是"渲染出坏配置"。
    private static string ServerNames(SiteSpec site)
    {
        SiteNameValidator.Ensure(site.Name, nameof(site));
        foreach (var alias in site.Alias)
            SiteNameValidator.Ensure(alias, nameof(site));

        return site.Alias.Count == 0 ? site.Name : $"{site.Name} {string.Join(' ', site.Alias)}";
    }

    // 路径统一为 Unix 风格（nginx conf 在 Windows 下也接受正斜杠）。
    private static string ToUnixPath(string path) => path.Replace('\\', '/');
}
