using System.Globalization;
using System.IO;
using System.Text;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Environment;

/// <summary>
/// 环境注入渲染器（I5 / A17 渲染生效 / P3 第 3 步）。
/// 将模块环境贡献（PathSegments + Variables）渲染为子进程可用的环境变量字典：
/// - PATH 段按 Priority 升序拼接，{root} 替换为安装根，前置到宿主 PATH 之前；
/// - 私有变量直接写入字典（不含敏感信息，不覆盖宿主已显式设置的变量）。
/// 决策：渲染为静态函数（纯函数无 IO），由 LifecycleCoordinator 启动时调用注入子进程。
/// ponytail: 完整 LayeredSnapshot CAS 广播（A4 全局快照中心）留 P3 后续，此处先服务级注入。
/// </summary>
public static class EnvRenderer
{
    /// <summary>PATH 环境变量名（跨平台统一为 "PATH"，子进程由 .NET 运行时映射）。</summary>
    public const string PathKey = "PATH";

    /// <summary>PATH 段分隔符（Windows 用 ';'，Unix 用 ':'；按 OS 选择）。</summary>
    private static readonly char Separator = Path.PathSeparator;

    /// <summary>
    /// 渲染指定模块的环境注入为子进程环境字典。
    /// 仅渲染该模块自身的贡献（服务级注入）；全局快照合并留 A4 完整实现。
    /// </summary>
    /// <param name="contribution">模块环境贡献声明（可为 null=无贡献）。</param>
    /// <param name="installRoot">安装根绝对路径（{root} 替换值）。</param>
    /// <param name="hostEnv">宿主环境变量（用于继承 PATH 基线；null=用当前进程环境）。</param>
    /// <returns>渲染后的环境字典（PATH 已前置模块段 + 私有变量）。</returns>
    public static Dictionary<string, string> Render(
        EnvironmentContributionData? contribution,
        string installRoot,
        IReadOnlyDictionary<string, string>? hostEnv = null)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 1. 继承宿主 PATH 基线（子进程需能找到系统命令）。
        // 限定 System.Environment 避免与本命名空间 FlyEnv.Application.Environment 冲突。
        var basePath = hostEnv is not null && hostEnv.TryGetValue(PathKey, out var hp)
            ? hp
            : System.Environment.GetEnvironmentVariable(PathKey) ?? string.Empty;

        // 2. 渲染模块 PATH 段（按 Priority 升序，{root} 替换为安装根）。
        if (contribution is not null && contribution.PathSegments.Count > 0)
        {
            var modulePath = RenderPathSegments(contribution.PathSegments, installRoot);
            env[PathKey] = string.IsNullOrEmpty(basePath)
                ? modulePath
                : modulePath + Separator + basePath;
        }
        else
        {
            env[PathKey] = basePath;
        }

        // 3. 注入私有变量（不覆盖宿主已显式设置的；决策：模块变量是"补充"非"覆盖"）。
        if (contribution is not null)
        {
            foreach (var (key, value) in contribution.Variables)
            {
                if (!env.ContainsKey(key))
                    env[key] = value.Replace("{root}", installRoot, StringComparison.OrdinalIgnoreCase);
            }
        }

        // 4. 清掉继承来的 CLASSPATH。它是 Java 时代遗留的全局变量，宿主机上常见指向
        // 已不存在的旧 JDK（本机实测：CLASSPATH 里还写着 JDK 9 起就删掉的 lib\dt.jar）。
        // 托管服务用的 JVM/脚本应当只认自己安装根下的 classpath；继承宿主的会让
        // Elasticsearch 在 JarHell 阶段直接 NoSuchFileException 崩溃（实测 9.5.7）。
        // 子进程环境字典是「覆盖」语义，置空即可屏蔽宿主值，且不触碰宿主环境。
        env["CLASSPATH"] = string.Empty;

        return env;
    }

    /// <summary>
    /// 渲染 PATH 段为拼接字符串（按 Priority 升序，{root} 替换为安装根，Separator 拼接）。
    /// </summary>
    private static string RenderPathSegments(IReadOnlyList<PathSegment> segments, string installRoot)
    {
        // 按 Priority 升序排序（小=靠前）；同 Priority 保持声明顺序（稳定排序）。
        var ordered = segments.OrderBy(s => s.Priority);

        var sb = new StringBuilder();
        var first = true;
        foreach (var seg in ordered)
        {
            if (!first)
                sb.Append(Separator);
            first = false;

            // {root} 替换为安装根（OrdinalIgnoreCase，兼容 {ROOT}/{Root}）。
            var absPath = seg.BinRelPath.Replace("{root}", installRoot, StringComparison.OrdinalIgnoreCase);
            // BinRelPath 可能就是相对路径（如 "bin"），拼接为绝对路径。
            if (!Path.IsPathRooted(absPath))
                absPath = Path.Combine(installRoot, absPath);
            sb.Append(absPath);
        }
        return sb.ToString();
    }
}
