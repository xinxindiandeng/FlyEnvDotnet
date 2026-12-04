using System.IO;
using System.Linq;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 判断「这个模块本地到底装没装」——决定模块页要不要摆出配置/日志/扩展页签。
/// <para>
/// 判据用**文件系统**而不是包索引：包索引是异步的（<c>ListAsync</c> 每次读文件），
/// 而模块页是在导航时同步构造的，为了几个页签在 UI 线程上等一次 IO 不值得；
/// 另外真正决定"页签有没有内容"的本来就是磁盘——目录在，conf/ini/log 才在。
/// </para>
/// <para>
/// **失败一律当"已装"**（fail-open）：藏掉入口而不给任何解释，用户只会以为功能没了；
/// 多显示一个空页签的代价远小于"点不到"。宿主没提供模块目录（空字符串）同样按已装处理。
/// </para>
/// </summary>
internal static class ModuleInstallProbe
{
    /// <summary>模块是否已安装（模块目录下存在至少一个版本目录）。</summary>
    /// <param name="modulesDir">模块安装根目录（空=未知）。</param>
    /// <param name="flag">模块标记。</param>
    /// <returns>true=已安装（或无法判断，按已安装处理）。</returns>
    public static bool IsInstalled(string modulesDir, ModuleFlag flag)
    {
        if (string.IsNullOrWhiteSpace(modulesDir))
            return true;

        try
        {
            var dir = Path.Combine(modulesDir, flag.Name);
            return Directory.Exists(dir) && Directory.EnumerateDirectories(dir).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
