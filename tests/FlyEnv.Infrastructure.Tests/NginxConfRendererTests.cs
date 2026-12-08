using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Sites;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// nginx conf 渲染契约测试（A15 反代 / P4 结转补强）。
/// 覆盖：反代 location → proxy_pass 块；SSL 双 server 块（80 跳转 + 443 证书）。
/// </summary>
public sealed class NginxConfRendererTests
{
    [Fact(DisplayName = "反代：ReverseProxy 规则 → location ^~ + proxy_pass 块渲染")]
    public void Render_ReverseProxy_RendersLocationAndProxyPass()
    {
        var site = new SiteSpec
        {
            Name = "api.test",
            Root = @"C:\sites\api",
            Port = 8080,
            ReverseProxy = new[]
            {
                new ReverseProxyRule { Path = "/api", Url = "http://127.0.0.1:3000" },
            },
        };

        var conf = NginxConfRenderer.Render(site);

        conf.Should().Contain("location ^~ /api {");
        conf.Should().Contain("proxy_pass http://127.0.0.1:3000;");
        // 反代必备转发头（Host/X-Real-IP/X-Forwarded-*）。
        conf.Should().Contain("proxy_set_header Host $http_host;");
        conf.Should().Contain("proxy_set_header X-Forwarded-Proto $scheme;");
    }

    [Fact(DisplayName = "SSL：useSsl → 80 跳转块 + 443 ssl 监听与证书行")]
    public void Render_Ssl_RendersRedirectAndCertificate()
    {
        var site = new SiteSpec
        {
            Name = "ssl.test",
            Root = "/sites/ssl",
            Port = 80,
            SslPort = 443,
            Ssl = new SiteSsl { UseSsl = true, Cert = @"C:\certs\ssl.test.crt", Key = @"C:\certs\ssl.test.key" },
        };

        var conf = NginxConfRenderer.Render(site);

        // 80 → 443 301 跳转块。
        conf.Should().Contain("return 301 https://$host:443$request_uri;");
        // 443 ssl 监听 + 证书（路径转 Unix 风格）。
        conf.Should().Contain("listen 443 ssl;");
        // IPv6 双栈：80/443 都要有 [::] 监听，否则 [::1] 访问被拒。
        conf.Should().Contain("listen [::]:80;").And.Contain("listen [::]:443 ssl;");
        conf.Should().Contain("ssl_certificate     \"C:/certs/ssl.test.crt\";");
        conf.Should().Contain("ssl_certificate_key \"C:/certs/ssl.test.key\";");
    }

    [Fact(DisplayName = "PHP：只给 Type=php（版本为空）也要渲染 fastcgi 转发")]
    public void Render_TypePhpWithoutVersion_RendersFastcgi()
    {
        var site = new SiteSpec { Name = "demo.test", Root = @"C:\sites\demo", Port = 8080, Type = "php" };

        var conf = NginxConfRenderer.Render(site);

        conf.Should().Contain("fastcgi_pass 127.0.0.1:9000;");
    }

    /// <summary>非法站点名 → 渲染即抛错，绝不产出可注入的配置文本。</summary>
    [Theory(DisplayName = "非法站点名/别名 → 渲染抛 ArgumentException")]
    [InlineData("a.test\nroot /;")]
    [InlineData("../evil")]
    [InlineData("a.test;")]
    public void Render_InvalidName_Throws(string name)
    {
        var site = new SiteSpec { Name = name, Root = "/sites/x", Port = 80 };

        var act = () => NginxConfRenderer.Render(site);

        act.Should().Throw<ArgumentException>();
    }

    /// <summary>非法别名同样拒绝（别名与主域名一样进 server_name）。</summary>
    [Fact(DisplayName = "非法别名 → 渲染抛 ArgumentException")]
    public void Render_InvalidAlias_Throws()
    {
        var site = new SiteSpec
        {
            Name = "ok.test",
            Alias = ["good.test", "bad.test\nroot /;"],
            Root = "/sites/x",
            Port = 80,
        };

        var act = () => NginxConfRenderer.Render(site);

        act.Should().Throw<ArgumentException>();
    }

    /// <summary>
    /// 版本库/环境文件必须拦成 404：站点根目录通常就是代码仓库，
    /// `.git/config` 里有远端地址与令牌，`.env` 里有数据库口令，默认会被当普通文件吐出去。
    /// </summary>
    [Fact(DisplayName = "安全：.git/.env/.htaccess 等 → return 404 且排在 php 转发之前")]
    public void Render_BlocksVcsAndEnvFiles()
    {
        var site = new SiteSpec { Name = "repo.test", Root = "/sites/repo", Port = 80, Type = "php" };

        var conf = NginxConfRenderer.Render(site);

        conf.Should().Contain("location ~ ^/(\\.git|\\.svn|\\.hg|\\.env|\\.htaccess|\\.user\\.ini|\\.project)(/|$) {");
        conf.Should().Contain("        return 404;");

        // 顺序即优先级：正则 location 按书写顺序匹配，拦截块必须写在 fastcgi 转发之前，
        // 否则 `/.git/x.php` 会先落进 php 处理器（本机 80 端口对局域网也是开着的）。
        var blockAt = conf.IndexOf("location ~ ^/(\\.git", StringComparison.Ordinal);
        var phpAt = conf.IndexOf("fastcgi_pass", StringComparison.Ordinal);
        blockAt.Should().BeGreaterThan(0).And.BeLessThan(phpAt);
    }

    /// <summary>ACME 校验目录单独放行：签发/续期证书时校验方要能取到 /.well-known/acme-challenge/*。</summary>
    [Fact(DisplayName = "安全：/.well-known/ 放行（ACME http-01）")]
    public void Render_AllowsWellKnown()
    {
        var conf = NginxConfRenderer.Render(new SiteSpec { Name = "acme.test", Root = "/sites/acme", Port = 80 });

        conf.Should().Contain("location ~ ^/\\.well-known/ {");
        conf.Should().Contain("allow all;");
    }

    /// <summary>静态资源缓存：图片 30 天、js/css 12 小时，且不打访问日志（量最大、最没信息量）。</summary>
    [Fact(DisplayName = "性能：静态资源 expires 30d/12h + access_log off")]
    public void Render_StaticAssetsExpires()
    {
        var conf = NginxConfRenderer.Render(new SiteSpec { Name = "static.test", Root = "/sites/s", Port = 80 });

        conf.Should().Contain("location ~* \\.(gif|jpg|jpeg|png|bmp|webp|svg|ico|swf)$ {");
        conf.Should().Contain("expires 30d;");
        conf.Should().Contain("location ~* \\.(js|css)$ {");
        conf.Should().Contain("expires 12h;");
        conf.Should().Contain("access_log off;");

        // 不能写 `error_log off`：nginx 不认这个取值，会把它当成名为 "off" 的日志文件。
        conf.Should().NotContain("error_log off");
    }

    /// <summary>
    /// 站点独立日志：access_log/error_log 必须指向 {logDir}/{name}.log 与 .error.log。
    /// 不给的话所有站点混在 nginx 全局日志里，按域名排查问题无从下手。
    /// 路径必须绝对并转成 unix 分隔符——nginx 的相对路径以自身 prefix 为基准。
    /// </summary>
    [Fact(DisplayName = "日志：每个站点写自己的 access_log / error_log")]
    public void Render_WritesPerSiteLogs()
    {
        var conf = NginxConfRenderer.Render(
            new SiteSpec { Name = "log.test", Root = "/sites/l", Port = 80 },
            rewritePath: null,
            logDir: @"C:\flyenv\vhost\logs");

        conf.Should().Contain("access_log \"C:/flyenv/vhost/logs/log.test.log\";");
        conf.Should().Contain("error_log  \"C:/flyenv/vhost/logs/log.test.error.log\";");
    }

    /// <summary>
    /// 不传 logDir 时一个日志行都不写：这是纯函数单测/无运行目录场景的退化形态，
    /// 不能凭空生成一个相对路径（nginx 会把它当 prefix 下的文件）。
    /// </summary>
    [Fact(DisplayName = "日志：未给 logDir 时不写日志行（不生成相对路径）")]
    public void Render_WithoutLogDir_OmitsLogLines()
    {
        var conf = NginxConfRenderer.Render(new SiteSpec { Name = "nolog.test", Root = "/sites/n", Port = 80 });

        conf.Should().NotContain("access_log \"");
        conf.Should().NotContain("error_log  \"");
    }

    /// <summary>
    /// SSL 站点：日志只写在 443 服务块，80 跳转块不写。
    /// 两处都写同一文件会让 301 记录打乱服务请求的时序（上游模板是单块双 listen，没有这个问题；
    /// 我们拆成 80 跳转 + 443 服务后必须显式决定落在哪一块）。
    /// </summary>
    [Fact(DisplayName = "日志：SSL 站点只把日志写在 443 服务块")]
    public void Render_SslSite_LogsOnlyInServiceBlock()
    {
        var conf = NginxConfRenderer.Render(
            new SiteSpec
            {
                Name = "ssl-log.test",
                Root = "/sites/sl",
                Port = 80,
                SslPort = 443,
                Ssl = new SiteSsl
                {
                    UseSsl = true,
                    Cert = "/sites/sl/cert.pem",
                    Key = "/sites/sl/key.pem",
                },
            },
            rewritePath: null,
            logDir: "/flyenv/vhost/logs");

        // 80 跳转块以 return 301 结束，块内不应出现日志行。
        var redirectBlock = conf[..conf.IndexOf("    return 301", StringComparison.Ordinal)];
        redirectBlock.Should().NotContain("access_log");
        conf.Should().Contain("access_log \"/flyenv/vhost/logs/ssl-log.test.log\";");
    }
}
