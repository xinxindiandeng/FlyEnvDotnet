using FlyEnv.Core.Errors;
using FlyEnv.Core.Sites;

namespace FlyEnv.Application.Sites;

/// <summary>
/// 站点管理面（UI 站点页 / CLI <c>site</c> 分组共用的四个动作）。
/// <para>
/// 存在的理由：<see cref="SiteCoordinator"/> 的构造函数要六件依赖（单飞锁/事件总线/持久化/
/// hosts/证书/网关），而"点一下编辑按钮把表单灌进 VM"这类判断跟它们一点关系都没有。
/// 有了这层接口，VM 单测可以给一个 20 行的替身，不必造整套 nginx 网关。
/// </para>
/// </summary>
public interface ISiteAdmin
{
    /// <summary>列出全部站点。</summary>
    IReadOnlyList<SiteSpec> ListSites();

    /// <summary>查询单个站点（不存在返回 null）。</summary>
    SiteSpec? FindSite(string name);

    /// <summary>读取站点生成的 vhost conf 文本（不存在返回 null）。</summary>
    string? GetVhostConfig(string name);

    /// <summary>保存手动编辑的 vhost conf：nginx -t 通过才生效，失败回滚。</summary>
    Task<OperationResult> SaveVhostConfigAsync(string name, string content, CancellationToken ct);

    /// <summary>创建站点（hosts → SSL → conf → nginx -t → reload → 持久化）。</summary>
    /// <param name="site">站点定义。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="skipHosts">跳过 hosts 写入（无管理员权限时）。</param>
    Task<OperationResult> CreateSiteAsync(SiteSpec site, CancellationToken ct, bool skipHosts = false);

    /// <summary>
    /// 修改站点：在现有定义上改字段，未改的字段原样保留（含 PHP 版本/SSL/反代/重写）。
    /// </summary>
    /// <param name="originalName">当前站点名（域名）。</param>
    /// <param name="mutate">收到旧定义，返回新定义（只改要改的字段）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="skipHosts">跳过 hosts 写入。</param>
    Task<OperationResult> UpdateSiteAsync(
        string originalName, Func<SiteSpec, SiteSpec> mutate, CancellationToken ct, bool skipHosts = false);

    /// <summary>删除站点（hosts/conf 还原）。</summary>
    /// <param name="name">站点名。</param>
    /// <param name="ct">取消令牌。</param>
    Task<OperationResult> DeleteSiteAsync(string name, CancellationToken ct);
}
