namespace FlyEnv.Core.Sites;

/// <summary>
/// 站点名校验（安全边界：必须同时是"合法主机名"与"合法文件名"）。
/// </summary>
/// <remarks>
/// 站点名会被拼进三类高危位置，因此不能只挡空格：
/// <list type="number">
/// <item>文件路径（<c>{name}.conf</c> / <c>{name}.pem</c> / <c>{name}.key</c>）——含 <c>../</c> 即路径穿越；</item>
/// <item>nginx 指令（<c>server_name {name};</c>）——含换行或 <c>;</c> 即配置注入；</item>
/// <item>hosts 行（<c>127.0.0.1 {name}</c>）——含换行即 hosts 注入。</item>
/// </list>
/// 白名单：ASCII 字母/数字/<c>-</c>/<c>_</c>，点分段，每段 1–63 字符且不以 <c>-</c> 开头或结尾；
/// 总长 ≤ 253；整串不以点或连字符开头/结尾。该集合同时排除路径分隔符、换行、nginx 元字符与
/// Windows 保留字符（<c>* ? : " &lt; &gt; |</c>）。
/// </remarks>
public static class SiteNameValidator
{
    /// <summary>域名总长上限（RFC 1035）。</summary>
    public const int MaxLength = 253;

    private const int MaxLabelLength = 63;

    /// <summary>判断站点名是否合法（域名 + 文件名双重约束）。</summary>
    /// <param name="name">站点名。</param>
    /// <returns>true=合法。</returns>
    public static bool IsValid(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxLength)
            return false;

        // 首尾不得是点或连字符：避免生成 ".conf"（隐藏文件）与 "-x" 这类歧义名。
        if (name[0] is '.' or '-' || name[^1] is '.' or '-')
            return false;

        var labelStart = 0;
        for (var i = 0; i <= name.Length; i++)
        {
            if (i < name.Length && name[i] != '.')
                continue;

            var length = i - labelStart;
            if (length is 0 or > MaxLabelLength)
                return false; // 空段（连续点/首尾点）或超长段。
            if (!IsValidLabel(name.AsSpan(labelStart, length)))
                return false;

            labelStart = i + 1;
        }

        return true;
    }

    /// <summary>断言站点名合法；不合法抛 <see cref="ArgumentException"/>（纵深防御的最后一道）。</summary>
    /// <param name="name">站点名。</param>
    /// <param name="paramName">参数名（异常信息用）。</param>
    public static void Ensure(string? name, string paramName = "name")
    {
        if (!IsValid(name))
            throw new ArgumentException($"非法站点名：'{name}'", paramName);
    }

    private static bool IsValidLabel(ReadOnlySpan<char> label)
    {
        if (label[0] == '-' || label[^1] == '-')
            return false;

        foreach (var c in label)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
                return false;
        }

        return true;
    }
}
