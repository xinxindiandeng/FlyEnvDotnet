using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace FlyEnv.Core.Utilities;

/// <summary>
/// PHP 扩展指令类型（php.ini 中 extension= 与 zend_extension= 两类）。
/// </summary>
public enum PhpExtensionKind
{
    /// <summary>普通扩展（extension=…）。</summary>
    Extension,

    /// <summary>Zend 扩展（zend_extension=…，如 opcache/xdebug）。</summary>
    ZendExtension,
}

/// <summary>
/// php.ini 中一条扩展指令行的解析结果（不可变；行号用于调试与排序展示）。
/// </summary>
public sealed record PhpExtensionLine
{
    /// <summary>行号（0 基，原文件顺序）。</summary>
    public required int LineNumber { get; init; }

    /// <summary>扩展类型。</summary>
    public required PhpExtensionKind Kind { get; init; }

    /// <summary>扩展展示名（去目录与 .dll/.so 后缀；如 php_curl.dll → php_curl）。</summary>
    public required string Name { get; init; }

    /// <summary>指令值原文（未归一，如 "php_curl.dll"）。</summary>
    public required string RawValue { get; init; }

    /// <summary>行首原空白（保留缩进风格）。</summary>
    public required string Indent { get; init; }

    /// <summary>当前是否启用（未被注释）。</summary>
    public required bool Enabled { get; init; }

    /// <summary>原始行是否以分号注释开头（Disabled 行的常见形态）。</summary>
    public required bool WasComment { get; init; }

    /// <summary>重建成目标状态的行文本（enabled=true 去注释；false 加 "; "）。</summary>
    public string Render(bool enabled)
    {
        var directive = Kind == PhpExtensionKind.ZendExtension ? "zend_extension" : "extension";
        return enabled ? $"{Indent}{directive}={RawValue}" : $"{Indent};{directive}={RawValue}";
    }
}

/// <summary>
/// php.ini 扩展开关编辑器（FUNC-04 模块独特能力·PHP 扩展管理数据面）。
/// 纯文本/无 IO：给定 ini 内容解析出扩展指令行集合，并按目标状态重写（启=去注释，禁=加注释）。
/// 规约：
///  - 匹配 extension= / zend_extension= 指令（允许 '=' 两侧空白、行首空白、';' 或 '; ' 注释前缀）；
///  - 值取到行尾或首个分号（行尾内联注释在启用重建时丢弃）；
///  - 其它指令/空行/注释原样保留；换行风格跟随原文本首处检测；
///  - 允许启停已被注释的同名扩展（示例 ini 常预置注释行），VM 层负责同名去重展示。
/// </summary>
public static class PhpIniEditor
{
    // 扩展指令行：可选行首空白 → 可选分号注释前缀(可能带空格) → 指令键 → '=' → 值(到行尾/分号)。
    private static readonly Regex DirectiveRx = new(
        @"^(?<indent>[ \t]*)(?:;+[ \t]*)?" +
        @"(?<key>zend_extension|extension)\s*=\s*(?<value>[^;\r\n]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>解析 ini 内容中的扩展指令行。</summary>
    /// <param name="content">php.ini 全文。</param>
    /// <returns>扩展行列表（按原文件顺序；仅含 extension/zend_extension 指令行）。</returns>
    public static IReadOnlyList<PhpExtensionLine> Parse(string content)
    {
        var lines = SplitLines(content);
        var result = new List<PhpExtensionLine>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var match = DirectiveRx.Match(raw);
            if (!match.Success)
                continue;

            var key = match.Groups["key"].Value;
            var value = match.Groups["value"].Value.Trim();
            if (value.Length == 0)
                continue;

            result.Add(new PhpExtensionLine
            {
                LineNumber = i,
                Kind = string.Equals(key, "zend_extension", StringComparison.OrdinalIgnoreCase)
                    ? PhpExtensionKind.ZendExtension
                    : PhpExtensionKind.Extension,
                Name = NormalizeName(value),
                RawValue = value,
                Indent = match.Groups["indent"].Value,
                Enabled = !StartsComment(raw),
                WasComment = StartsComment(raw),
            });
        }
        return result;
    }

    /// <summary>
    /// 按目标状态重写 ini 内容：对所有命中 <paramref name="isTarget"/> 的扩展行
    /// 应用 enabled/deleted 语义（启=去注释 / 禁=加注释）；未命中行原样保留。
    /// </summary>
    /// <param name="content">原 ini 内容。</param>
    /// <param name="isTarget">选择要重写的扩展行（VM 按展示条目 Name+Kind 匹配）。</param>
    /// <param name="enabled">目标状态（true=启用取消注释；false=禁用加注释）。</param>
    /// <returns>重写后的完整 ini 内容（未命中行字节级保留）。</returns>
    public static string ApplyEnabled(string content, Func<PhpExtensionLine, bool> isTarget, bool enabled)
    {
        var lines = SplitLines(content);
        var newline = DetectNewline(content);
        var changed = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var match = DirectiveRx.Match(raw);
            if (!match.Success)
                continue;
            var value = match.Groups["value"].Value.Trim();
            if (value.Length == 0)
                continue;

            var entry = new PhpExtensionLine
            {
                LineNumber = i,
                Kind = string.Equals(match.Groups["key"].Value, "zend_extension", StringComparison.OrdinalIgnoreCase)
                    ? PhpExtensionKind.ZendExtension
                    : PhpExtensionKind.Extension,
                Name = NormalizeName(value),
                RawValue = value,
                Indent = match.Groups["indent"].Value,
                Enabled = !StartsComment(raw),
                WasComment = StartsComment(raw),
            };
            if (!isTarget(entry))
                continue;

            var target = entry.Render(enabled);
            if (!string.Equals(raw, target, StringComparison.Ordinal))
            {
                lines[i] = target;
                changed = true;
            }
        }
        return changed ? string.Join(newline, lines) : content;
    }

    /// <summary>是否已启用行内存在对应条目（VM 刷新去重用）。</summary>
    public static bool HasEnabled(IReadOnlyList<PhpExtensionLine> lines, string name, PhpExtensionKind kind)
    {
        foreach (var line in lines)
        {
            if (line.Kind == kind
                && string.Equals(line.Name, name, StringComparison.OrdinalIgnoreCase)
                && line.Enabled)
                return true;
        }
        return false;
    }

    /// <summary>值归一为展示名：剥引号 → 剥目录 → 去 .dll/.so/.dylib 后缀。</summary>
    private static string NormalizeName(string value)
    {
        var name = value.Trim().Trim('"').Trim();
        var slash = name.LastIndexOfAny(new[] { '/', '\\' });
        if (slash >= 0)
            name = name[(slash + 1)..];
        var dot = name.IndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    private static bool StartsComment(string line)
    {
        var idx = 0;
        while (idx < line.Length && (line[idx] == ' ' || line[idx] == '\t'))
            idx++;
        return idx < line.Length && line[idx] == ';';
    }

    // 按行拆分（保留空行），不做 TrimEnd 以免破坏原文格式。
    private static string[] SplitLines(string content)
        => content.Replace("\r\n", "\n").Split('\n');

    private static string DetectNewline(string content)
        => content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
}
