using System.Text;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Ui;

/// <summary>
/// 模块 UI 元数据解析（P8 总览 §3.3 数据扩展）。
/// 侧边栏/模块主视图**只认 <see cref="ModuleDescriptor"/>**，显示名按 descriptor 派生；
/// 图标不再是"每模块一张图"，而是由显示名派生的**双字母标记**（见 <see cref="Monogram"/>）。
/// 新增模块不改 UI 代码。
///
/// 为什么不再维护"模块 → emoji"表：71 个模块需要 71 条数据，且 emoji 由系统字体渲染，
/// 跨机器形状/配色不一致、不跟随主题（详见 <see cref="IconGlyphs"/> 注释）。
/// 双字母标记由名字派生，新增模块零维护，且在长列表里比"同类模块同一个图标"更能定位。
/// </summary>
internal static class ModuleUiMeta
{
    /// <summary>模块显示名：descriptor.DisplayName 优先，否则 Flag 名（kebab → Title）。</summary>
    public static string DisplayName(ModuleDescriptor d)
        => string.IsNullOrWhiteSpace(d.DisplayName) ? Title(d.Flag.Name) : d.DisplayName;

    /// <summary>模块图标标记（由显示名派生；1–2 个字符）。</summary>
    public static string Monogram(ModuleDescriptor d) => Monogram(DisplayName(d));

    /// <summary>
    /// 显示名 → 双字母标记：
    /// 拉丁名取前两个字母/数字（跳过 - _ . 空格），CJK 名取首字。
    /// 例：nginx→NG、mariadb→MA、mongodb→MO、n8n→N8、站点管理→站。
    /// 退化输入（空名/纯符号）返回 "?"，不抛异常（界面不为脏数据崩）。
    /// </summary>
    public static string Monogram(string? name)
    {
        var text = name?.Trim();
        if (string.IsNullOrEmpty(text))
            return "?";

        // CJK 取首字：两个汉字在 24px 底块里放不下（会缩到不可读）。
        if (IsCjk(text[0]))
            return text[..1].ToUpperInvariant();

        var buffer = new StringBuilder(2);
        foreach (var ch in text)
        {
            if (!char.IsLetterOrDigit(ch))
                continue;
            buffer.Append(char.ToUpperInvariant(ch));
            if (buffer.Length == 2)
                break;
        }
        return buffer.Length == 0 ? "?" : buffer.ToString();
    }

    private static bool IsCjk(char ch)
        => ch is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';

    // kebab-case → Title Case（nginx → Nginx；nodejs → Nodejs）。
    private static string Title(string name)
    {
        if (string.IsNullOrEmpty(name))
            return name;
        return char.ToUpperInvariant(name[0]) + name[1..];
    }
}
