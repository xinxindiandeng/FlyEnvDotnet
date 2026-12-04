namespace FlyEnv.Core.Utilities;

/// <summary>
/// 语义版本比较（FUNC-06 修复：版本号按字符串排序导致 9.0.0 &gt; 10.0.0 的缺陷）。
/// 规则：按 '.' 分段；每段先比较数字前缀（数值），数值相等再比较后缀
/// （SemVer pre-release 语义：无后缀 &gt; 有后缀；后缀按序）。
/// 用于包版本列表/默认启动版本/版本切换目标的排序。
/// </summary>
public static class SemVersion
{
    /// <summary>比较两个版本串（null 视为最小）。</summary>
    public static int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;

        var pa = Split(a);
        var pb = Split(b);
        var n = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < n; i++)
        {
            var sa = i < pa.Length ? pa[i] : string.Empty;
            var sb = i < pb.Length ? pb[i] : string.Empty;
            var cmp = CompareSegment(sa, sb);
            if (cmp != 0)
                return cmp;
        }
        return 0;
    }

    /// <summary>比较两个版本串（升序比较器，供 OrderBy/List.Sort 使用）。</summary>
    public static int CompareAscending(string? a, string? b) => Compare(a, b);

    private static string[] Split(string version) => version.Split('.');

    // 段比较：数字前缀数值比较 → 后缀（pre-release 语义：无后缀 > 有后缀）。
    private static int CompareSegment(string a, string b)
    {
        var na = LeadingNumber(a);
        var nb = LeadingNumber(b);
        var numCmp = CompareNumeric(na, nb);
        if (numCmp != 0)
            return numCmp;

        var ra = a.Substring(na.Length);
        var rb = b.Substring(nb.Length);
        if (ra.Length == 0 && rb.Length > 0)
            return 1; // 无后缀（正式版）> 有后缀（pre-release）
        if (ra.Length > 0 && rb.Length == 0)
            return -1;
        return string.CompareOrdinal(ra, rb);
    }

    // 提取数字前缀（"10.0-beta" 分段后段为 "0-beta" → "0"；"10" → "10"）。
    private static string LeadingNumber(string segment)
    {
        var i = 0;
        while (i < segment.Length && char.IsAsciiDigit(segment[i]))
            i++;
        return segment.Substring(0, i);
    }

    // 数值比较（逐位，避免溢出；数字前缀为空视为 0）。
    private static int CompareNumeric(string a, string b)
    {
        // 去前导零后按长度/字典序比较。
        var ta = a.TrimStart('0');
        var tb = b.TrimStart('0');
        if (ta.Length != tb.Length)
            return ta.Length.CompareTo(tb.Length);
        return string.CompareOrdinal(ta, tb);
    }
}

/// <summary>版本串升序比较器（IComparer&lt;string&gt;，供 OrderBy 稳定排序）。</summary>
public sealed class SemVersionComparer : IComparer<string>
{
    /// <summary>共享实例。</summary>
    public static SemVersionComparer Instance { get; } = new();

    /// <inheritdoc />
    public int Compare(string? x, string? y) => SemVersion.Compare(x, y);
}
