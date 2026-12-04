using FlyEnv.Core.Errors;
using FlyEnv.Core.Sites;

namespace FlyEnv.Application.Sites;

/// <summary>
/// 「创建站点」这一动作的最小接缝（A15 的一步封装）。
///
/// 存在理由：<see cref="SiteCoordinator"/> 的构造需要 keyedLock / hosts / 证书 / 网关 / 审计 / 日志
/// 六个依赖，UI 层单测若要造它就得连带造一个 nginx 网关。把「建站」收敛成一个方法接口后，
/// UI 视图模型可以用一个十几行的替身测完自己的判断（有没装包、有没有选 PHP、域名合法否），
/// 而真实装配仍然只有一条路（<see cref="SiteCoordinatorSiteCreator"/> 直连协调器）。
/// </summary>
public interface ISiteCreator
{
    /// <summary>创建/更新站点。</summary>
    /// <param name="site">站点定义。</param>
    /// <param name="skipHosts">跳过 hosts 写入（无管理员权限时用：conf 照写，域名需自行解析）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>成功或带错误码的失败。</returns>
    Task<OperationResult> CreateAsync(SiteSpec site, bool skipHosts, CancellationToken ct);
}

/// <summary>
/// <see cref="ISiteCreator"/> 的正式实现：直通 <see cref="SiteCoordinator.CreateSiteAsync"/>。
/// 不做任何加工（校验、hosts、nginx -t、reload、审计都在协调器里），避免两处事实源。
/// </summary>
public sealed class SiteCoordinatorSiteCreator : ISiteCreator
{
    private readonly SiteCoordinator _sites;

    /// <summary>构造接缝。</summary>
    /// <param name="sites">站点协调器（A15 数据面）。</param>
    public SiteCoordinatorSiteCreator(SiteCoordinator sites) => _sites = sites;

    /// <inheritdoc />
    public Task<OperationResult> CreateAsync(SiteSpec site, bool skipHosts, CancellationToken ct)
        => _sites.CreateSiteAsync(site, ct, skipHosts);
}
