namespace FlyEnv.Application.Lifecycle;

/// <summary>
/// binLayout 路径渲染助手（开发文档 M 层）。
/// binLayout[0] 的 {root} 占位符替换为安装根；生命周期与站点网关共用。
/// ponytail: 多 bin 服务按 startTemplate 选择留后续（当前全部服务单 bin 入口）。
/// </summary>
internal static class ServiceBinPath
{
    /// <summary>
    /// 渲染可执行入口全路径；binLayout 空返回 null。
    /// </summary>
    public static string? Render(string installRoot, IReadOnlyList<string> binLayout)
    {
        if (binLayout.Count == 0)
            return null;
        return binLayout[0].Replace("{root}", installRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 渲染启动参数：逐项替换 {root} 占位符（可空 → 空数组）。
    /// 逐项替换而非拼成一条命令行：参数边界由 ArgumentList 保证，含空格的安装路径不会被拆开。
    /// </summary>
    public static IReadOnlyList<string> RenderArguments(string installRoot, IReadOnlyList<string>? startArguments)
    {
        if (startArguments is null || startArguments.Count == 0)
            return Array.Empty<string>();

        var rendered = new string[startArguments.Count];
        for (var i = 0; i < startArguments.Count; i++)
            rendered[i] = startArguments[i].Replace("{root}", installRoot, StringComparison.OrdinalIgnoreCase);
        return rendered;
    }
}
