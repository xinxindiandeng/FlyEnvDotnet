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
}
