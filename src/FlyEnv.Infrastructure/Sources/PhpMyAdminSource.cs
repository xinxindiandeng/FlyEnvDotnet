using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Infrastructure.Sources;

/// <summary>
/// 内置 phpMyAdmin 版本源（2026-12-03 对齐上游 FlyEnv 时补）。
///
/// 为什么不能走 OneEnv 聚合源：实测 POST api.one-env.com/api/version/fetch 传
/// <c>app=phpmyadmin</c> 直接返回 HTTP 400（该接口只认「被它托管的服务型程序」，
/// nginx/php/mysql/apache/mariadb 都在列，phpMyAdmin 不在）。上游 FlyEnv 同样不把
/// phpMyAdmin 当模块：它是 MySQL 工具栏上的「一键建站」——下载 phpMyAdmin、
/// 建 <c>phpmyadmin.test</c> 站点、交给 nginx + PHP 提供。所以这里补一个**范围极小**的
/// 专用源，只回答 phpmyadmin，其它模块一律返回空（不产生任何网络请求）。
///
/// 版本事实源取官方发布页 <c>https://www.phpmyadmin.net/files/</c> 上的
/// <c>phpMyAdmin-{version}-all-languages.zip</c> 链接：这是官方「全部语言包」的
/// 稳定命名，比硬编码版本列表更能跟上上游发布（实测该页可解析出 152 个版本）。
/// 下载基址用 <c>https://files.phpmyadmin.net/phpMyAdmin/{version}/</c>（官方 CDN，
/// 实测 HEAD 200）。失败一律降级为空列表，交由上层 failover（与 OneEnvSource 同策略）。
/// </summary>
public sealed class PhpMyAdminSource : IPackageSource
{
    private const string FilesPage = "https://www.phpmyadmin.net/files/";
    private const string DownloadBase = "https://files.phpmyadmin.net/phpMyAdmin/";

    // 包名集中在 PackageConventions（UI 扩展页与 CLI 用同一份，避免三处各写一遍字符串）。
    private const string PackageName = PackageConventions.PhpMyAdminPackage;

    // 只保留最近的若干版本：发布页列了 150+ 个历史版本，全量塞进 UI 没有意义，
    // 也没人会为了本地开发装 2013 年的 4.0。
    private const int MaxVersions = 24;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // 只认「全部语言包」这一种产物：它自带全部翻译与主题，解压即用；
    // -english.zip 缺语言文件、-all-languages.tar.gz 是给类 Unix 的。
    private static readonly Regex VersionPattern = new(
        @"phpMyAdmin-(\d+\.\d+\.\d+)-all-languages\.zip",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly HttpClient _http;

    /// <summary>构造 phpMyAdmin 源。</summary>
    /// <param name="http">注入的 HttpClient（与其它源共享同一实例）。</param>
    public PhpMyAdminSource(HttpClient http) => _http = http;

    /// <inheritdoc />
    public string SourceId => PackageConventions.SourceIdPrefixBuiltin + PackageName;

    /// <inheritdoc />
    public PackageSourceKind Kind => PackageSourceKind.UrlTemplate;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(PackageQuery query, CancellationToken ct)
    {
        // 范围隔离：本源码在注册表里属于「内置源」桶（对所有模块都会被调用），
        // 因此必须在这里短路，否则每次装 nginx 都会多打一次 phpmyadmin.net。
        if (!string.Equals(query.App.Name, PackageName, StringComparison.OrdinalIgnoreCase))
            return Array.Empty<OnlineVersionItem>();

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(Timeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, FilesPage);
            request.Headers.UserAgent.TryParseAdd("flyenv-desktop/1.0");
            // ResponseHeadersRead：**必须**。默认的 ResponseContentRead 会在 SendAsync 内部就把整个
            // 正文缓冲完，于是"响应体被截断"变成 SendAsync 抛异常，容错读取根本没机会接手
            // （实测：换成本选项前，截断场景直接降级为空列表）。改成流式后由 ReadBodyTolerantAsync 读。
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return Array.Empty<OnlineVersionItem>();

            var html = await ReadBodyTolerantAsync(response, linked.Token).ConfigureAwait(false);
            return Parse(html);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Array.Empty<OnlineVersionItem>(); // 超时按降级处理（真正的取消仍上抛）
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Array.Empty<OnlineVersionItem>(); }
    }

    /// <summary>
    /// 容错读取响应体：官方发布页在本机网络下会被**确定性截断**，读多少算多少。
    ///
    /// 实测（2026-12-04）：<c>https://www.phpmyadmin.net/files/</c> 声明 257,064 字节，
    /// 但每次都在 97,544 字节处断开（Python / PowerShell / .NET 三条路径、连试 3 次完全一致，
    /// 不是网络抖动）。而 <c>ReadAsStringAsync</c> 遇到截断直接抛 IOException，
    /// 于是「页面里明明列着 55 个版本」被上层降级成「在线源没有可用版本」——
    /// phpMyAdmin 一键建站因此整条走不通。截断点之后的内容本来就只是更老的版本，
    /// 发布页把最新版列在最前面，所以保留已读部分即可满足「列出近期版本」的用途。
    /// </summary>
    /// <param name="response">HTTP 响应（内容流会被读取到断开或 EOF）。</param>
    /// <param name="ct">取消令牌。</param>
    internal static async Task<string> ReadBodyTolerantAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await ReadTolerantAsync(stream, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 从流里尽量读出文本；中途 IOException（含截断）时返回已读部分而不是抛。
    /// 单独抽出来是为了能用一个「读到一半就抛」的流直接验证容错，而不必真的去撞那台服务器。
    /// </summary>
    /// <param name="stream">内容流。</param>
    /// <param name="ct">取消令牌。</param>
    internal static async Task<string> ReadTolerantAsync(Stream stream, CancellationToken ct)
    {
        var builder = new StringBuilder(64 * 1024);
        // StreamReader 负责跨块的多字节字符边界，避免自己拼 UTF-8 时把汉字劈成两半。
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var buffer = new char[8192];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read == 0)
                    break;
                builder.Append(buffer, 0, read);
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            // 截断：保留已读内容（见方法注释）。真正的取消仍上抛。
        }
        return builder.ToString();
    }

    // 从发布页 HTML 中提取版本并按语义版本降序排列（纯函数：便于不经网络直接断言解析规则）。
    /// <summary>解析官方发布页 HTML，得到版本项（降序、去重、限量）。</summary>
    /// <param name="html">发布页 HTML。</param>
    /// <returns>版本项列表（不可变）。</returns>
    public static IReadOnlyList<OnlineVersionItem> Parse(string html)
    {
        if (string.IsNullOrEmpty(html))
            return Array.Empty<OnlineVersionItem>();

        var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in VersionPattern.Matches(html))
            versions.Add(m.Groups[1].Value);

        return versions
            .Select(v => (text: v, parsed: Version.TryParse(v, out var p) ? p : null))
            .OrderByDescending(x => x.parsed)
            .Take(MaxVersions)
            .Select(x => new OnlineVersionItem
            {
                Version = x.text,
                MVersion = x.parsed is null ? x.text : $"{x.parsed.Major}.{x.parsed.Minor}",
                Url = DownloadUrl(x.text),
                SourceId = PackageConventions.SourceIdPrefixBuiltin + PackageName,
            })
            .ToArray();
    }

    /// <summary>官方 CDN 下载地址（版本号同时出现在目录名与文件名里）。</summary>
    /// <param name="version">版本号（如 5.2.3）。</param>
    /// <returns>全部语言包 zip 的绝对地址。</returns>
    internal static string DownloadUrl(string version)
        => $"{DownloadBase}{version}/phpMyAdmin-{version}-all-languages.zip";
}
