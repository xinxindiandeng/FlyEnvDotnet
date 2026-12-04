using FlyEnv.Core.Events;

namespace FlyEnv.Core.Sites;

/// <summary>
/// 站点 SSL 配置（开发文档 C9 / A15）。
/// useSsl=用户开启 SSL；autoSsl=首次启动自动签发；cert/key=证书文件路径（签发后回填）。
/// </summary>
public sealed record SiteSsl
{
    /// <summary>是否启用 SSL。</summary>
    public bool UseSsl { get; init; }

    /// <summary>自动签发证书（首次启动时）。</summary>
    public bool AutoSsl { get; init; }

    /// <summary>证书文件路径（签发后回填）。</summary>
    public string Cert { get; init; } = string.Empty;

    /// <summary>私钥文件路径（签发后回填）。</summary>
    public string Key { get; init; } = string.Empty;
}

/// <summary>
/// Cloudflare Tunnel 隧道配置（A15 / P4 结转）：站点域名 → 本地 URL。
/// Enabled=true 时可经 TunnelCoordinator 拉起 cloudflared 托管进程（tunnel:{site} 单飞）。
/// </summary>
public sealed record SiteTunnel
{
    /// <summary>是否启用隧道。</summary>
    public bool Enabled { get; init; }

    /// <summary>本地服务地址（cloudflared --url，如 http://127.0.0.1:8080）。</summary>
    public string LocalUrl { get; init; } = "http://127.0.0.1:8080";
}

/// <summary>
/// 反向代理规则（开发文档 A15 / P3 第 5 步）：location {path} → proxy_pass {url}。
/// </summary>
public sealed record ReverseProxyRule
{
    /// <summary>location 匹配路径（如 /api）。</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>上游地址（如 http://127.0.0.1:3000）。</summary>
    public string Url { get; init; } = string.Empty;
}

/// <summary>
/// 站点规格（开发文档 C9 站点全字段 / A15）。
/// 一个站点 = 域名 + 根目录 + Web 服务端口 + 可选 SSL/PHP/重写/反代。
/// ponytail: projectPort/projectStartCommand/mark/bookmark 等 UI 元数据字段留 X4（P3 第 7 步）按需补。
/// </summary>
public sealed record SiteSpec
{
    /// <summary>站点域名（唯一标识，如 demo.test）。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>域名别名（hosts 同行追加）。</summary>
    public IReadOnlyList<string> Alias { get; init; } = Array.Empty<string>();

    /// <summary>站点根目录（绝对路径）。</summary>
    public string Root { get; init; } = string.Empty;

    /// <summary>站点类型（php|node|static…，决定渲染内容）。</summary>
    public string Type { get; init; } = "static";

    /// <summary>PHP 版本（php 类型时启用 php-fpm 转发，如 8.3）。</summary>
    public string? PhpVersion { get; init; }

    /// <summary>Web 服务端口。</summary>
    public int Port { get; init; } = 80;

    /// <summary>SSL 端口。</summary>
    public int SslPort { get; init; } = 443;

    /// <summary>SSL 配置。</summary>
    public SiteSsl Ssl { get; init; } = new();

    /// <summary>nginx 伪静态/重写规则（原样写入 rewrite 文件）。</summary>
    public string Rewrite { get; init; } = string.Empty;

    /// <summary>反向代理规则。</summary>
    public IReadOnlyList<ReverseProxyRule> ReverseProxy { get; init; } = Array.Empty<ReverseProxyRule>();

    /// <summary>Cloudflare Tunnel 配置（P4 结转；默认关闭）。</summary>
    public SiteTunnel Tunnel { get; init; } = new();
}

/// <summary>
/// 站点变更事件（开发文档 C7 / A15 步骤⑥ 广播）。
/// </summary>
public sealed record SiteChanged : DomainEvent
{
    /// <summary>站点域名。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>true=创建/更新，false=删除。</summary>
    public bool Created { get; init; }
}

/// <summary>
/// 站点存储契约（开发文档 A15 / A6）。
/// 基础 CRUD 供协调器编排；持久化实现见 Infrastructure。
/// </summary>
public interface ISiteStore
{
    /// <summary>保存站点（不存在则新增）。</summary>
    Task SaveAsync(SiteSpec site, CancellationToken ct);

    /// <summary>移除站点。</summary>
    Task RemoveAsync(string name, CancellationToken ct);

    /// <summary>按域名查询。</summary>
    SiteSpec? Find(string name);

    /// <summary>列出全部站点。</summary>
    IReadOnlyList<SiteSpec> List();
}
