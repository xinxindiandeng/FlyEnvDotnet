using System.IO;

namespace FlyEnv.Application.Packages;

/// <summary>
/// 托管版本目录的边界校验（删除前的唯一闸门）。
/// <para>
/// 语义对齐上游 FlyEnv 的 <c>ManagedVersionDirectory</c>——递归删除最危险的失败模式是
/// 「删到了不是自己的东西」，所以这里只回答一个问题：**这个目录确实由我们托管吗**。
/// 三条判据缺一不可：
/// ① 必须是模块根目录的**严格子目录**（分隔符感知：<c>app-other</c> 不属于 <c>app</c>）；
/// ② 路径链上不允许出现符号链接 / junction —— 否则递归删除会顺着链接删到别处；
/// ③ 目录必须真实存在（校验与删除之间可能被替换，所以调用方删前再调一次）。
/// </para>
/// <para>
/// 只做校验、不做删除：判定是纯函数，可单测；删除留给 <see cref="PackageManager"/>。
/// </para>
/// </summary>
public static class ManagedVersionPath
{
    // Windows 路径不区分大小写；Linux/macOS 区分。用错一边就是"校验通过但删错"或"合法路径被拒"。
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>目标是否为根目录的严格子目录（不是根本身，也不允许 <c>..</c> 逃逸）。</summary>
    /// <param name="root">托管根目录（如 paths.modules）。</param>
    /// <param name="target">待判定路径。</param>
    /// <returns>true=严格子目录。</returns>
    public static bool IsStrictDescendant(string root, string target)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(target))
            return false;

        string fullRoot;
        string fullTarget;
        try
        {
            fullRoot = Trim(Path.GetFullPath(root));
            fullTarget = Trim(Path.GetFullPath(target));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false; // 非法路径（含 NUL 字符等）：一律不算托管
        }

        if (fullTarget.Equals(fullRoot, PathComparison))
            return false; // 根目录本身不是"子目录"——删它等于删掉所有模块

        // 必须带分隔符比较：只比前缀会把 /modules/app-other 判成 /modules/app 的子目录。
        return fullTarget.StartsWith(fullRoot + Path.DirectorySeparatorChar, PathComparison);
    }

    /// <summary>
    /// 目录是否由我们托管（可安全递归删除）。
    /// </summary>
    /// <param name="modulesRoot">模块根目录。</param>
    /// <param name="target">待删除目录。</param>
    /// <param name="reason">不托管时的原因（写日志/错误详情用，不面向最终用户）。</param>
    /// <returns>true=可以删。</returns>
    public static bool IsManaged(string modulesRoot, string target, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(modulesRoot) || string.IsNullOrWhiteSpace(target))
        {
            reason = "root or target missing";
            return false;
        }

        if (!IsStrictDescendant(modulesRoot, target))
        {
            reason = "not a strict descendant of modules root";
            return false;
        }

        string fullRoot;
        string fullTarget;
        try
        {
            fullRoot = Trim(Path.GetFullPath(modulesRoot));
            fullTarget = Trim(Path.GetFullPath(target));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "invalid path";
            return false;
        }

        if (!Directory.Exists(fullTarget))
        {
            reason = "directory missing";
            return false;
        }

        // 逐段检查链接：链接可能出现在中间任何一层（modules/app/current → 别处）。
        var relative = Path.GetRelativePath(fullRoot, fullTarget);
        var current = fullRoot;
        foreach (var part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if (new DirectoryInfo(current).LinkTarget is not null)
                {
                    reason = "symbolic link or junction in path";
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                reason = "cannot inspect path component";
                return false;
            }
        }

        return true;
    }

    // 去掉尾部分隔符：Path.GetFullPath 会保留 "C:\x\" 的尾斜杠，直接拼分隔符会变成 "C:\x\\"。
    private static string Trim(string path)
        => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
