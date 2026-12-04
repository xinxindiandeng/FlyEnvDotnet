using System.Globalization;
using FlyEnv.Core.Sites;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Application.Sites;

/// <summary>
/// phpMyAdmin 建站计划：把「已装的 phpMyAdmin 解压目录 + 选中的 PHP 版本 + 域名 + 端口」
/// 折算成一个 <see cref="SiteSpec"/>，或者给出**为什么不能建**。
///
/// 存在理由（对齐上游语义）：上游 FlyEnv 把 phpMyAdmin 做成 MySQL 工具栏上的一键按钮，
/// 点下去隐含了「根目录 = phpMyAdmin 解压目录、类型 = php、快 cgi 转发到 PHP」这些约定。
/// 本项目把这层约定显式化成一个纯函数，UI/CLI 都能调，且不必为了测一条规则去造站点协调器。
///
/// 边界：这里只做**计划**（纯计算 + 目录存在性检查），不写 hosts、不碰 nginx、不落盘。
/// </summary>
public static class PhpMyAdminSitePlanner
{
    /// <summary>默认域名（与上游 demo 一致；用户可改）。</summary>
    public const string DefaultDomain = "phpmyadmin.test";

    /// <summary>默认 Web 端口。</summary>
    public const int DefaultPort = 80;

    /// <summary>
    /// 生成建站计划。
    /// </summary>
    /// <param name="extractDir">已安装的 phpMyAdmin 解压目录（作为站点根目录）。</param>
    /// <param name="phpVersion">选中的 PHP 版本（如 8.4.28；空=未选）。</param>
    /// <param name="domain">域名（如 phpmyadmin.test）。</param>
    /// <param name="port">Web 端口（&lt;=0 或 &gt;65535 时回落默认 80）。</param>
    /// <returns>成功带 Spec；失败带错误码与可直接展示的消息。</returns>
    public static PhpMyAdminSitePlan Plan(string? extractDir, string? phpVersion, string? domain, int port)
    {
        if (string.IsNullOrWhiteSpace(extractDir) || !Directory.Exists(extractDir))
            return PhpMyAdminSitePlan.Fail("app.pma.notInstalled", ApplicationStrings.PmaNotInstalled);

        if (string.IsNullOrWhiteSpace(phpVersion))
            return PhpMyAdminSitePlan.Fail("app.pma.phpRequired", ApplicationStrings.PmaPhpRequired);

        var name = (domain ?? string.Empty).Trim();
        if (!SiteNameValidator.IsValid(name))
            return PhpMyAdminSitePlan.Fail("app.site.invalidName", string.Format(
                CultureInfo.CurrentCulture, ApplicationStrings.SiteInvalidName, name));

        var spec = new SiteSpec
        {
            Name = name,
            Root = extractDir!,
            Type = "php",
            PhpVersion = phpVersion!.Trim(),
            Port = port is > 0 and <= 65535 ? port : DefaultPort,
            SslPort = 443,
        };
        return PhpMyAdminSitePlan.Ok(spec);
    }
}

/// <summary>
/// 建站计划结果。用「错误码 + 消息」而不是抛异常：调用方是 UI，需要把原因直接显示给用户。
/// </summary>
public sealed record PhpMyAdminSitePlan
{
    /// <summary>计划出的站点（失败时为 null）。</summary>
    public SiteSpec? Spec { get; init; }

    /// <summary>失败错误码（成功时为 null）。</summary>
    public string? ErrorCode { get; init; }

    /// <summary>失败消息（可直接展示，成功时为 null）。</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>是否成功。</summary>
    public bool Succeeded => ErrorCode is null && Spec is not null;

    /// <summary>成功结果。</summary>
    /// <param name="spec">站点定义。</param>
    /// <returns>计划。</returns>
    public static PhpMyAdminSitePlan Ok(SiteSpec spec) => new() { Spec = spec };

    /// <summary>失败结果。</summary>
    /// <param name="code">错误码。</param>
    /// <param name="message">可展示消息。</param>
    /// <returns>计划。</returns>
    public static PhpMyAdminSitePlan Fail(string code, string message)
        => new() { ErrorCode = code, ErrorMessage = message };
}
