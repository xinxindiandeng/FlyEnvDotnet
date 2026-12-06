namespace FlyEnv.Infrastructure.Download;

/// <summary>
/// GitHub 下载镜像配置（备用下载源，**默认关闭**）。
///
/// 为什么需要：OneEnv 接口返回的包地址绝大多数是 github.com 发布物；国内网络下直连
/// GitHub 经常出现连接重置/极慢，表现为「安装卡住→停滞超时」。镜像前缀（ghproxy 风格）
/// 可以把同一地址改写成 <c>{mirror}/https://github.com/...</c> 中转下载。
///
/// 为什么默认关闭：镜像方是第三方，内容不受我们控制；包又普遍没有官方哈希可校验。
/// 只有用户显式设置环境变量 <c>FLYENV_GITHUB_MIRRORS</c>（分号/逗号分隔，仅接受 https）
/// 才启用，顺序为「先直连、失败再逐个镜像」——直连能通就绝不经过第三方。
/// </summary>
public static class DownloadMirrorConfig
{
    /// <summary>镜像前缀环境变量（例：<c>https://ghfast.top/;https://gh-proxy.com/</c>）。</summary>
    public const string EnvVar = "FLYENV_GITHUB_MIRRORS";

    // 只有这些 GitHub 承载主机会走镜像：发布物下载页与资产 CDN。
    private static readonly string[] GitHubHosts =
    [
        "github.com",
        "www.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "raw.githubusercontent.com",
        "codeload.github.com",
    ];

    /// <summary>读取环境变量并解析镜像前缀列表。</summary>
    /// <returns>镜像前缀（无配置=空列表）。</returns>
    public static IReadOnlyList<string> FromEnvironment()
        => Parse(Environment.GetEnvironmentVariable(EnvVar));

    /// <summary>解析镜像前缀：仅保留合法 https 绝对地址，去重、去尾部斜杠。</summary>
    /// <param name="raw">环境变量原文（可 null）。</param>
    /// <returns>镜像前缀列表。</returns>
    public static IReadOnlyList<string> Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<string>();

        var result = new List<string>();
        foreach (var part in raw.Split([';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // 只接受 https：镜像本身就是中间人，明文 http 会额外暴露完整下载内容。
            if (!Uri.TryCreate(part, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                continue;

            var prefix = part.TrimEnd('/');
            if (!result.Contains(prefix, StringComparer.OrdinalIgnoreCase))
                result.Add(prefix);
        }

        return result;
    }

    /// <summary>该地址是否属于 GitHub 托管（仅这类地址允许改写为镜像地址）。</summary>
    /// <param name="url">原始下载地址。</param>
    /// <returns>是 GitHub 地址返回 true。</returns>
    public static bool IsGitHubUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && GitHubHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 生成镜像候选地址（ghproxy 风格：<c>{prefix}/{原始完整 URL}</c>）。
    /// 非 GitHub 地址返回空列表（绝不把非 GitHub 下载交给第三方）。
    /// </summary>
    /// <param name="url">原始下载地址。</param>
    /// <param name="mirrors">镜像前缀列表。</param>
    /// <returns>按配置顺序的镜像地址。</returns>
    public static IReadOnlyList<string> Candidates(string url, IReadOnlyList<string> mirrors)
    {
        if (mirrors.Count == 0 || !IsGitHubUrl(url))
            return Array.Empty<string>();

        var list = new string[mirrors.Count];
        for (var i = 0; i < mirrors.Count; i++)
            list[i] = $"{mirrors[i]}/{url}";
        return list;
    }
}
