namespace FlyEnv.Ipc.Protocol;

/// <summary>
/// 协议版本兼容性（开发文档 A2 / P5 A10 滚动替换前置）。
/// 单一事实源：当前协议版本 + 兼容判定 + requires 范围检查，
/// 替代此前散落于 IpcRouter / ProtocolHello / ModuleHostClient 的三处硬编码 "1"。
/// 版本语法："major" 或 "major.minor"（如 "1"、"1.1"）；解析失败 fail-closed 视为不兼容。
/// </summary>
public static class ProtocolCompatibility
{
    /// <summary>当前进程实现的协议版本（v1）。</summary>
    public const string Current = "1";

    /// <summary>
    /// 握手兼容判定（IpcRouter 双端协商用）：
    /// 主版本相等 且 服务端次版本 ≥ 客户端次版本 → 兼容
    /// （服务端新版向后兼容旧客户端；跨主版本不兼容，走废弃期流程）。
    /// </summary>
    /// <param name="serverVersion">服务端协议版本。</param>
    /// <param name="clientVersion">客户端协议版本。</param>
    /// <returns>true=兼容。</returns>
    public static bool IsCompatible(string serverVersion, string clientVersion)
    {
        if (!TryParse(serverVersion, out var server) || !TryParse(clientVersion, out var client))
            return string.Equals(serverVersion, clientVersion, StringComparison.Ordinal); // 非法版本：严格相等兜底。
        return server.Major == client.Major && server.Minor >= client.Minor;
    }

    /// <summary>
    /// requires 范围检查（A10 滚动替换用）：新实例声明的协议要求是否被当前版本满足。
    /// 支持语法（fail-closed，语法外一律拒绝）：
    /// "1" / "^1"（主版本 1 任意次版本）、"1.2" / "&gt;=1.2" / "^1.2"（主版本 1 且次版本 ≥ 2）。
    /// </summary>
    /// <param name="requires">要求范围表达式（新实例声明）。</param>
    /// <param name="current">当前实现版本（默认 Current）。</param>
    /// <returns>true=满足要求。</returns>
    public static bool Satisfies(string requires, string? current = null)
    {
        current ??= Current;
        var expression = requires.Trim().TrimStart('^');
        if (expression.StartsWith(">=", StringComparison.Ordinal))
            expression = expression[2..];

        if (!TryParse(expression, out var required) || !TryParse(current, out var have))
            return false; // 非法表达式/版本：拒绝（宁保守不误放行）。
        return have.Major == required.Major && have.Minor >= required.Minor;
    }

    // 解析 "major[.minor]"（忽略前导 v；缺省 minor=0）。
    private static bool TryParse(string? version, out (int Major, int Minor) parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(version))
            return false;
        var text = version.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];

        var dot = text.IndexOf('.');
        var majorPart = dot < 0 ? text : text[..dot];
        var minorPart = dot < 0 ? "0" : text[(dot + 1)..];
        if (dot >= 0 && minorPart.Contains('.'))
            return false; // 仅支持两级。

        // 解析成功须回写 parsed（曾遗漏：所有版本退化为 (0,0) 彼此误兼容）。
        if (!int.TryParse(majorPart, out var major) || !int.TryParse(minorPart, out var minor)
            || major < 0 || minor < 0)
            return false;
        parsed = (major, minor);
        return true;
    }
}
