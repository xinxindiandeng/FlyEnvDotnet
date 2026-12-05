using System.IO;

namespace FlyEnv.Application.Lifecycle;

/// <summary>
/// binLayout 路径渲染助手（开发文档 M 层）。
/// binLayout[0] 的 {root} 占位符替换为安装根；生命周期与站点网关共用。
/// ponytail: 多 bin 服务按 startTemplate 选择留后续（当前全部服务单 bin 入口）。
/// </summary>
/// <remarks>
/// 公开（而非 internal）的理由：宿主层要「在启动之前」回答"这个模块的可执行文件在哪"——
/// CLI 的 <c>privilege status/grant</c> 要给 <c>setcap</c> 的目标路径，
/// 商店全量遍历要判特权端口。这些调用都发生在 <c>LifecycleCoordinator</c> 之外，
/// 若各自复制一遍 <c>{root}</c> 渲染规则，分隔符统一那个坑（见 <see cref="Render"/>）
/// 迟早会在某个复制品里丢掉。
/// </remarks>
public static class ServiceBinPath
{
    /// <summary>
    /// 渲染可执行入口全路径；binLayout 空返回 null。
    /// </summary>
    /// <remarks>
    /// 渲染后统一分隔符：档案里写的是 <c>{root}/php-cgi.exe</c>（正斜杠，跨平台书写友好），
    /// 替换后就成了 <c>C:\...\1.0.0/php-cgi.exe</c> 这种混合分隔符。进程启动能容忍，
    /// 但 shim 是 <c>.cmd</c> 脚本——cmd.exe 对正斜杠的解析历来是坑（某些位置会被当开关），
    /// 而且日志/报错里混着两种分隔符也很难排查。所以在 Windows 上统一成正斜杠以外的本机分隔符。
    /// 只做「/ → 本机分隔符」单向转换：Unix 上文件名里的反斜杠是合法字符，不能反向替换。
    /// </remarks>
    public static string? Render(string installRoot, IReadOnlyList<string> binLayout)
    {
        if (binLayout.Count == 0)
            return null;
        var rendered = binLayout[0].Replace("{root}", installRoot, StringComparison.OrdinalIgnoreCase);
        return Path.DirectorySeparatorChar == '/'
            ? rendered
            : rendered.Replace('/', Path.DirectorySeparatorChar);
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
