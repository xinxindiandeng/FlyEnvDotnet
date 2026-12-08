using System.Globalization;

namespace FlyEnv.Core.Sites;

/// <summary>
/// 站点域名输入的解析失败原因。
/// </summary>
public enum SiteAddressError
{
    /// <summary>解析成功。</summary>
    None,

    /// <summary>输入里没有域名（空串，或只有协议头/路径）。</summary>
    Empty,

    /// <summary>域名里带的端口不合法（非数字或超出 1–65535）。</summary>
    BadPort,
}

/// <summary>
/// 解析出的站点地址：归一化域名（小写、无协议/路径/端口）+ 可选端口。
/// </summary>
/// <param name="Name">归一化域名（直接可用于 <see cref="SiteNameValidator"/>）。</param>
/// <param name="Port">域名里显式给出的端口；null=没给。</param>
public readonly record struct SiteAddress(string Name, int? Port);

/// <summary>
/// 站点域名输入解析：把「用户实际会粘贴的东西」收敛成域名 + 端口。
/// </summary>
/// <remarks>
/// 为什么需要它（2026-12-08 对照上游 <c>Host/Edit.vue</c> 的 <c>applyPortFromName</c>）：
/// 从浏览器地址栏复制来的地址是 <c>http://demo.test:8080/</c> 这种形状，
/// 直接丢给 <see cref="SiteNameValidator"/> 会因 ':'、'/' 被判「域名无效」——
/// 用户看到的是"我明明填了对的域名"，实际是我把端口当成了域名的一部分。
/// <para>
/// 上游的处理是两步：<c>new URL(...)</c> 取 <c>hostname</c> 落到站点名，端口回填到端口字段。
/// 这里用同一套语义，但不依赖 URI 类型（它会把 <c>demo.test</c> 这类单段名字判成无效，
/// 而单段名字在本机 hosts 场景完全合法）。
/// </para>
/// <para>
/// 空/不合法端口**不静默丢弃**：<c>demo.test:abc</c> 必须报「端口不合法」，
/// 而不是把 ':' 留在域名里再报一句"域名无效"（那是错误的归因）。
/// </para>
/// </remarks>
public static class SiteAddressParser
{
    /// <summary>最小合法端口。</summary>
    public const int MinPort = 1;

    /// <summary>最大合法端口。</summary>
    public const int MaxPort = 65535;

    /// <summary>
    /// 解析站点域名输入。
    /// </summary>
    /// <param name="raw">
    /// 原始输入。带协议头（或协议相对 <c>//host</c>）时按 URL 处理：路径/查询/片段一律丢弃；
    /// 不带协议头时只容忍结尾多余斜杠，其它分隔符保留（由 <see cref="SiteNameValidator"/> 判非法）。
    /// </param>
    /// <param name="address">解析结果（失败时为 default）。</param>
    /// <param name="error">失败原因。</param>
    /// <returns>true=解析成功（注意：域名本身是否合法仍由 <see cref="SiteNameValidator"/> 判定）。</returns>
    public static bool TryParse(string? raw, out SiteAddress address, out SiteAddressError error)
    {
        address = default;
        error = SiteAddressError.None;

        var text = raw?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            error = SiteAddressError.Empty;
            return false;
        }

        // 协议头：取 "://" 之后。不枚举具体协议——粘贴来的可能是 http/https，也可能是 devtools 里的任意 scheme。
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        var hadScheme = scheme >= 0;
        if (hadScheme)
        {
            text = text[(scheme + 3)..];
        }
        else if (text.StartsWith("//", StringComparison.Ordinal))
        {
            text = text[2..]; // 协议相对地址（//host/path）：浏览器/devtools 里复制出来就是这个形状。
            hadScheme = true;
        }

        if (hadScheme)
        {
            // 真 URL 才有路径的意义：地址栏粘过来必然带 `/xxx?y=1`，全丢掉。
            var cut = text.IndexOfAny(['/', '\\', '?', '#']);
            if (cut >= 0)
                text = text[..cut];
        }
        else
        {
            // 没有协议头时只容忍"手滑多打了结尾斜杠"（`demo.test/`）；
            // 其余分隔符原样保留，交给 SiteNameValidator 判非法。
            // 为什么不一并截断：静默把 `a/b` 变成 `a`，等于替用户改了域名——
            // 他要建的是哪个站点只有他自己知道，报"域名无效"比猜一个更诚实。
            text = text.TrimEnd('/');
        }

        // userinfo（user:pass@host）：'@' 之前不是域名。
        var at = text.LastIndexOf('@');
        if (at >= 0)
            text = text[(at + 1)..];

        if (text.Length == 0)
        {
            error = SiteAddressError.Empty;
            return false;
        }

        int? port = null;
        var colon = text.LastIndexOf(':');
        if (colon >= 0)
        {
            var portText = text.AsSpan(colon + 1);
            if (!TryParsePort(portText, out var parsed))
            {
                error = SiteAddressError.BadPort;
                return false;
            }

            port = parsed;
            text = text[..colon];
        }

        if (text.Length == 0)
        {
            error = SiteAddressError.Empty;
            return false;
        }

        // 域名大小写不敏感（nginx/hosts/DNS 都是），统一小写也让 "DEMO.TEST" 与 "demo.test" 归到同一条记录。
        address = new SiteAddress(text.ToLowerInvariant(), port);
        return true;
    }

    // 端口必须全数字且落在 1–65535。不接受前导 '+'/'-'/'0x'：这些都是"看起来像端口"的东西，
    // 猜它的语义比直接报错更糟。
    private static bool TryParsePort(ReadOnlySpan<char> text, out int port)
    {
        port = 0;
        if (text.Length == 0)
            return false;
        foreach (var c in text)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            return false;
        if (parsed is < MinPort or > MaxPort)
            return false;

        port = parsed;
        return true;
    }
}
