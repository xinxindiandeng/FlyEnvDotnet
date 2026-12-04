using System.Text.RegularExpressions;
using FlyEnv.Core.Errors;

namespace FlyEnv.Infrastructure.Execution;

/// <summary>
/// 版本探测工具（P2 M1 第③步 / 验收清单 7、坑 3）。
/// 经 ICommandExecutor 执行探测命令，合并 stdout+stderr 后按正则匹配版本号
/// （覆盖如 `nginx -v` 将版本输出到 stderr 的变体）。
/// 正则由 PlatformProfile.versionProbe 数据驱动（运行时 Regex；IL2026 已在全局 NoWarn，
/// P7 可对固定探测改用 GeneratedRegex 源生成）。
/// </summary>
public sealed class VersionProbe
{
    private readonly ICommandExecutor _executor;

    /// <summary>构造版本探测。</summary>
    /// <param name="executor">命令执行器（I1）。</param>
    public VersionProbe(ICommandExecutor executor) => _executor = executor;

    /// <summary>
    /// 探测版本：执行命令 → 合并输出 → 正则匹配，返回首个捕获组。
    /// 探测失败/未命中返回 null（不抛，交由调用方降级）。
    /// </summary>
    /// <param name="fileName">可执行文件（PATH 内命令名或全路径）。</param>
    /// <param name="args">参数数组（禁 shell 拼接）。</param>
    /// <param name="regex">版本正则（须含一个捕获组）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>版本号；未命中为 null。</returns>
    public async Task<string?> ProbeAsync(string fileName, IReadOnlyList<string> args, string regex, CancellationToken ct)
    {
        var result = await _executor.RunAsync(new CommandRequest { FileName = fileName, Arguments = args }, ct).ConfigureAwait(false);

        // 决策：合并 stdout+stderr 再匹配（部分工具版本输出走 stderr，验收坑 3）。
        var output = (result.StandardOutput ?? string.Empty) + "\n" + (result.StandardError ?? string.Empty);
        var match = Regex.Match(output, regex);
        return match.Success && match.Groups.Count > 1 ? match.Groups[1].Value : null;
    }
}
