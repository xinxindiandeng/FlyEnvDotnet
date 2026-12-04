using System.Collections.Concurrent;
using System.Globalization;

namespace FlyEnv.Core.Localization;

/// <summary>
/// 本地化字符串目录。
/// key → 文案（默认 zh-CN），按 culture 取用；未注册时返回 key 本身（fail-closed，不抛）。
/// 设计：纯 BCL 集合 + 无反射 + 无序列化（AOT 安全，满足 FLY-RED）；线程安全（ConcurrentDictionary）。
/// 键约定：{layer}.{domain}.{member} 小写点分（如 app.ipc.callTimeout），与错误码同风格，
/// P7 由 X7 源生成强类型 key 并换 JSON 语言包承载时，本类为接缝（IStringCatalog）。
/// </summary>
public static class StringCatalog
{
    /// <summary>默认 culture（简体中文）。</summary>
    public const string DefaultCulture = "zh-CN";

    // 复合键 "{culture}\u0001{key}"；culture 归一化小写，OrdinalIgnoreCase 比较，读写并发安全。
    private static readonly ConcurrentDictionary<string, string> Entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 注册文案（幂等覆盖；各层字典类静态构造时调用，CLR 保证首访前执行）。
    /// </summary>
    /// <param name="key">层级键（如 "app.snapshot.storeMissing"）。</param>
    /// <param name="value">文案（可含 {0} 占位符，由调用方 string.Format）。</param>
    /// <param name="culture">culture；null/空白 = 默认 zh-CN。</param>
    /// <exception cref="ArgumentNullException">key/value 为空时抛出。</exception>
    public static void Register(string key, string value, string? culture = DefaultCulture)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        Entries[ComposeKey(Normalize(culture), key)] = value;
    }

    /// <summary>
    /// 取文案：精确 culture → zh-CN 回退 → 原 key 兜底（fail-closed）。
    /// </summary>
    /// <param name="key">键。</param>
    /// <param name="culture">请求 culture；null/空白 = 当前 UI culture（未命中回退 zh-CN）。</param>
    /// <returns>文案；未注册时返回 key 本身。</returns>
    public static string Get(string key, string? culture = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var requested = Normalize(culture);
        if (Entries.TryGetValue(ComposeKey(requested, key), out var exact))
            return exact;

        // 精确 culture 未命中 → 回退默认（zh-CN）。
        var fallbackCulture = Normalize(DefaultCulture);
        if (!string.Equals(requested, fallbackCulture, StringComparison.Ordinal)
            && Entries.TryGetValue(ComposeKey(fallbackCulture, key), out var fallback))
            return fallback;

        return key;
    }

    /// <summary>
    /// 清空测试专用条目（仅前缀 "test." 的键；保留生产注册，避免与并行测试互相干扰）。
    /// 仅供测试隔离，经 InternalsVisibleTo 暴露给测试工程。
    /// </summary>
    internal static void ResetForTests()
    {
        foreach (var composite in Entries.Keys
                     .Where(static k => k.IndexOf('\u0001') >= 0 && k[(k.IndexOf('\u0001') + 1)..].StartsWith("test.", StringComparison.Ordinal))
                     .ToArray())
        {
            Entries.TryRemove(composite, out _);
        }
    }

    private static string ComposeKey(string culture, string key) => culture + "\u0001" + key;

    // culture 归一化：null/空白 → 当前 UI culture（空则默认）；Trim + ToLowerInvariant。
    private static string Normalize(string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture))
        {
            var current = CultureInfo.CurrentUICulture.Name;
            return string.IsNullOrWhiteSpace(current) ? DefaultCulture.ToLowerInvariant() : current.ToLowerInvariant();
        }
        return culture.Trim().ToLowerInvariant();
    }
}

/// <summary>
/// 字符串目录契约（P7 换 JSON/X7 源生成 key 的实现接缝）。
/// 生产代码经静态 StringCatalog 访问；本接口供未来可替换实现（语言包热更、注入目录）使用。
/// </summary>
public interface IStringCatalog
{
    /// <summary>注册文案（幂等覆盖）。</summary>
    /// <param name="key">键。</param>
    /// <param name="value">文案。</param>
    /// <param name="culture">culture；空=zh-CN。</param>
    void Register(string key, string value, string? culture = StringCatalog.DefaultCulture);

    /// <summary>取文案（精确→zh-CN→key 兜底）。</summary>
    /// <param name="key">键。</param>
    /// <param name="culture">请求 culture。</param>
    /// <returns>文案。</returns>
    string Get(string key, string? culture = null);
}
