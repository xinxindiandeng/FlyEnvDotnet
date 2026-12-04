using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 路径列表的多行文本编解码（模块级与执行项级配置/日志共用）。
/// 格式：每行「名称|路径」，名称可省；路径内允许出现 <c>|</c>（按首个 <c>|</c> 切分）。
/// </summary>
internal static class CustomerPathText
{
    /// <summary>路径条目 → 多行文本。</summary>
    /// <param name="paths">路径条目。</param>
    /// <returns>每行一项的文本。</returns>
    public static string Format(IReadOnlyList<CustomerPathEntry> paths)
        => string.Join(Environment.NewLine, paths.Select(p =>
            string.IsNullOrWhiteSpace(p.Name) ? p.Path : p.Name + "|" + p.Path));

    /// <summary>多行文本 → 路径条目（忽略空行；空文本返回空集合）。</summary>
    /// <param name="text">多行文本。</param>
    /// <returns>路径条目。</returns>
    public static IReadOnlyList<CustomerPathEntry> Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<CustomerPathEntry>();

        var list = new List<CustomerPathEntry>();
        foreach (var raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pipe = raw.IndexOf('|');
            list.Add(pipe < 0
                ? new CustomerPathEntry { Path = raw }
                : new CustomerPathEntry { Name = raw[..pipe].Trim(), Path = raw[(pipe + 1)..].Trim() });
        }
        return list;
    }
}
