using FlyEnv.Core.Sites;

namespace FlyEnv.Application.Sites;

/// <summary>
/// 识别出的框架特征：名称（日志用）+ 伪静态规则 + 需要收进去的子目录。
/// </summary>
/// <param name="Name">框架名（仅用于日志/诊断，不进界面文案）。</param>
/// <param name="Rewrite">nginx 伪静态规则（整段写入 rewrite include 文件）。</param>
/// <param name="SubDir">需要作为站点根的子目录（如 Laravel 的 public）；null=保持用户给的根。</param>
public sealed record FrameworkProfile(string Name, string Rewrite, string? SubDir);

/// <summary>
/// 站点框架自动识别 + 伪静态自动填充（对照上游 <c>fork/module/Nginx/Host.ts</c> 的 autoFillNginxRewrite）。
/// </summary>
/// <remarks>
/// 为什么需要：PHP 框架几乎都不是"根目录放 index.php 就能跑"的——
/// Laravel/ThinkPHP 的入口在 <c>public/</c>，WordPress 的固定链接要靠 <c>try_files</c> 兜 route。
/// 不填这些规则时，用户建完站点打开只看到 404，而本工程的 UI 又没有伪静态编辑器，
/// 只能去手改 vhost conf。上游的做法是建站时按根目录特征自动填，这里沿用同一套判据。
/// <para>
/// **只在用户没填 rewrite 时生效**：显式给了规则就说明用户知道自己在做什么，不该被覆盖。
/// </para>
/// <para>
/// **根目录只按证据收进去**：判定 Laravel 靠 <c>vendor/laravel</c>，但把根改成 <c>public/</c>
/// 还要 <c>public/index.php</c> 真的存在——只有目录名相符就改根，会把站点指向一个空目录，
/// 那比不改更难解释（用户改的是"根目录"，看到的却是另一条路径）。
/// </para>
/// </remarks>
public static class FrameworkRewrite
{
    // 规则文本沿用上游（已在大量站点上验证过语义）；换行用 \n，nginx 在 Windows 下同样接受。
    private const string WordPressRules =
        "location /\n{\n\ttry_files $uri $uri/ /index.php?$args;\n}\n\nrewrite /wp-admin$ $scheme://$host$uri/ permanent;\n";

    private const string LaravelRules =
        "location / {\n\ttry_files $uri $uri/ /index.php$is_args$query_string;\n}\n";

    private const string YiiRules =
        "location / {\n    try_files $uri $uri/ /index.php?$args;\n}\n";

    private const string ThinkPhpRules =
        "location / {\n\tif (!-e $request_filename){\n\t\trewrite  ^(.*)$  /index.php?s=$1  last;   break;\n\t}\n}\n";

    /// <summary>
    /// 按根目录特征识别框架（未识别返回 null）。
    /// </summary>
    /// <param name="root">站点根目录（绝对路径）。</param>
    public static FrameworkProfile? Detect(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return null;

        // 顺序有讲究：ThinkPHP 的 <c>vendor/topthink</c> 与 Laravel 的 <c>vendor/laravel</c> 同层，
        // 判据互斥，但 WordPress 先判可以让"根目录里既有 wp-admin 又有 vendor"的混合部署走 WP 规则。
        if (HasDir(root, "wp-admin") && HasDir(root, "wp-content") && HasDir(root, "wp-includes"))
            return new FrameworkProfile("WordPress", WordPressRules, null);

        if (HasDir(root, "vendor/laravel"))
            return new FrameworkProfile("Laravel", LaravelRules, "public");

        if (HasDir(root, "vendor/yiisoft"))
            return new FrameworkProfile("Yii", YiiRules, "web");

        if (HasDir(root, "thinkphp") || HasDir(root, "vendor/topthink"))
            return new FrameworkProfile("ThinkPHP", ThinkPhpRules, "public");

        return null;
    }

    /// <summary>
    /// 给站点补上伪静态（只在 rewrite 为空且识别到框架时改动）。
    /// </summary>
    /// <param name="site">站点定义。</param>
    /// <returns>补完的站点定义（未识别/已有规则时原样返回）。</returns>
    public static SiteSpec Apply(SiteSpec site)
    {
        if (!string.IsNullOrWhiteSpace(site.Rewrite))
            return site;

        var profile = Detect(site.Root);
        if (profile is null)
            return site;

        var root = site.Root;
        if (profile.SubDir is { Length: > 0 } sub)
        {
            var candidate = Path.Combine(root, sub);

            // 已经是子目录（用户自己填了 public）就别再拼一层。
            if (!string.Equals(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)),
                    sub, StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(candidate, "index.php")))
            {
                root = candidate;
            }
        }

        return site with { Rewrite = profile.Rewrite, Root = root };
    }

    private static bool HasDir(string root, string relative)
        => Directory.Exists(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
}
