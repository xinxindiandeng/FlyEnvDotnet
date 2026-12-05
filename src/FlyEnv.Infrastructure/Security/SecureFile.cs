using System.Text;

namespace FlyEnv.Infrastructure.Security;

/// <summary>
/// 敏感文件写入助手：把"这个文件只该给本用户看"落成真实的权限位。
///
/// <para><b>为什么需要它</b>：.NET 在 Unix 上创建文件走的是进程 umask，桌面发行版通常是
/// <c>022</c> → 新建文件是 <c>0644</c>，**同机其他用户可读**。而我们写的几类文件恰好不该被读：</para>
/// <list type="bullet">
/// <item><c>audit.jsonl</c>：执行过的命令、站点域名、涉及路径；</item>
/// <item><c>notifications.jsonl</c>：安装失败原因（常含完整 URL 与本地绝对路径）；</item>
/// <item>提权通道的 <c>token</c> / <c>request.json</c>：前者是提权请求的授权凭据，
///   后者带着注入子进程的环境变量。这两个文件被读到，等于把"以管理员身份执行"的钥匙交出去。</item>
/// </list>
///
/// <para><b>为什么不只是 <c>File.WriteAllText</c> 之后再 chmod</b>：那样存在一个窗口期
/// （文件已创建、权限还没收紧），同机进程可以在这个窗口里读到内容。所以 Unix 上走
/// <see cref="FileStreamOptions.UnixCreateMode"/>，**创建那一刻**就是 0600。
/// 另外对已存在的文件补一次 chmod：升级前留下的 0644 老文件不会因为"新代码不重写它"而继续裸着。</para>
///
/// <para><b>Windows 上为什么什么都不做</b>：<c>%LOCALAPPDATA%</c> 下的文件默认只授予当前用户
/// 与 Administrators，不存在"同机其他普通用户可读"的问题；<c>File.SetUnixFileMode</c> 在
/// Windows 上直接抛 <see cref="PlatformNotSupportedException"/>。硬要跨平台统一成 ACL 编辑，
/// 收益低而失败模式多（继承 ACE 被破坏会让文件连本人都读不了）。</para>
/// </summary>
public static class SecureFile
{
    /// <summary>私有文件权限：仅属主可读写（<c>0600</c>）。</summary>
    private const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>私有目录权限：仅属主可进入（<c>0700</c>）。</summary>
    private const UnixFileMode PrivateDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// 以私有权限（<c>0600</c>）整体写入文本；父目录不存在时创建。
    /// </summary>
    /// <param name="path">目标文件路径。</param>
    /// <param name="content">文本内容（UTF-8，无 BOM）。</param>
    public static void WriteAllText(string path, string content)
    {
        EnsureParentDirectory(path);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, content);
            return;
        }

        // 创建即 0600：没有"先 0644 再 chmod"的窗口期。
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.Read,
            UnixCreateMode = PrivateFileMode,
        };
        using (var stream = new FileStream(path, options))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            writer.Write(content);
        }

        // 已存在的文件不会被 UnixCreateMode 改权限（它只对"新建"生效），补一刀。
        RestrictFile(path);
    }

    /// <summary>
    /// 以私有权限（<c>0600</c>）整体写入文本（异步版本；父目录不存在时创建）。
    /// </summary>
    /// <param name="path">目标文件路径。</param>
    /// <param name="content">文本内容（UTF-8，无 BOM）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>任务。</returns>
    public static async Task WriteAllTextAsync(string path, string content, CancellationToken ct)
    {
        EnsureParentDirectory(path);
        if (OperatingSystem.IsWindows())
        {
            await File.WriteAllTextAsync(path, content, Encoding.UTF8, ct).ConfigureAwait(false);
            return;
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.Read,
            UnixCreateMode = PrivateFileMode,
        };
        await using (var stream = new FileStream(path, options))
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        }

        RestrictFile(path);
    }

    /// <summary>
    /// 以私有权限（<c>0600</c>）追加一行文本（自动补换行）。
    /// </summary>
    /// <param name="path">目标文件路径。</param>
    /// <param name="line">单行内容（不应含换行符）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>任务。</returns>
    public static async Task AppendLineAsync(string path, string line, CancellationToken ct)
    {
        EnsureParentDirectory(path);
        var payload = line + "\n";
        if (OperatingSystem.IsWindows())
        {
            await File.AppendAllTextAsync(path, payload, Encoding.UTF8, ct).ConfigureAwait(false);
            return;
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.Append,
            Access = FileAccess.Write,
            Share = FileShare.Read,
            UnixCreateMode = PrivateFileMode,
        };
        await using (var stream = new FileStream(path, options))
        {
            var bytes = Encoding.UTF8.GetBytes(payload);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        }

        RestrictFile(path);
    }

    /// <summary>
    /// 同步版本（提权通道等同步路径用）：以私有权限追加一行。
    /// </summary>
    /// <param name="path">目标文件路径。</param>
    /// <param name="line">单行内容。</param>
    public static void AppendLine(string path, string line)
    {
        EnsureParentDirectory(path);
        if (OperatingSystem.IsWindows())
        {
            File.AppendAllText(path, line + "\n");
            return;
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.Append,
            Access = FileAccess.Write,
            Share = FileShare.Read,
            UnixCreateMode = PrivateFileMode,
        };
        using (var stream = new FileStream(path, options))
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            stream.Write(bytes);
        }

        RestrictFile(path);
    }

    /// <summary>
    /// 把已存在文件的权限收紧到 <c>0600</c>（幂等；文件不存在时静默返回）。
    /// </summary>
    /// <param name="path">文件路径。</param>
    public static void RestrictFile(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
            return;
        try
        {
            File.SetUnixFileMode(path, PrivateFileMode);
        }
        catch (IOException)
        {
            // 权限位收紧失败（只读挂载、非属主）不该让"写日志/写通知"这类旁路失败，
            // 由调用方决定是否关心——绝大多数调用点本来就是 best-effort。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上：非属主无法 chmod。文件仍可用，只是权限未收紧。
        }
    }

    /// <summary>
    /// 创建私有目录（<c>0700</c>）；已存在则补一次收紧。
    /// </summary>
    /// <param name="path">目录路径。</param>
    public static void EnsurePrivateDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, PrivateDirectoryMode);
        }
        catch (IOException) { /* 只读挂载等：保持现状 */ }
        catch (UnauthorizedAccessException) { /* 非属主：保持现状 */ }
    }

    /// <summary>
    /// 读取文件当前权限位（测试/诊断用；Windows 返回 null）。
    /// </summary>
    /// <param name="path">文件路径。</param>
    /// <returns>Unix 权限位；Windows 或文件不存在时为 null。</returns>
    public static UnixFileMode? TryGetUnixMode(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
            return null;
        return File.GetUnixFileMode(path);
    }

    // 父目录：只为"文件写不进去"这件事兜底，不改变父目录权限（父目录可能是用户自己的目录，
    // 未经许可收紧它的权限会影响用户其他文件）。
    private static void EnsureParentDirectory(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }
}
