using System.Globalization;
using System.Text;

namespace FlyEnv.E2ETests;

/// <summary>
/// 服务「装完起不来」时的取证助手：直接问被测产品自己装的那个程序，而不是猜。
/// </summary>
/// <remarks>
/// 为什么需要它：产品只说「启动后立即退出」时，E2E 若只把这句话原样转达，
/// 就等于把一个无法行动的失败丢给下一个人。这里补两样产品链路之外的旁证：
/// ① <c>nginx -t</c> 的语法检查（配置写错但进程还没来得及写日志时会命中）；
/// ② 安装目录里 <c>logs/error.log</c> 的尾巴（bind 失败这类运行时错误只写在这里）。
/// <para>
/// 只做取证、不做断言：这些信息进异常消息与证据目录，判断仍由人做。
/// </para>
/// </remarks>
internal static class ServiceDiagnostics
{
    private const int LogTailChars = 4000;

    /// <summary>
    /// 汇总 nginx 起不来的旁证（<c>nginx -t</c> + 安装目录 error.log 尾巴）。
    /// </summary>
    /// <param name="runPath">场景运行目录。</param>
    /// <returns>可直接拼进异常消息的多行文本（失败时不抛错）。</returns>
    public static async Task<string> ExplainNginxAsync(string runPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"[诊断] 运行目录：{runPath}");

        string? exe = null;
        string? root = null;
        try
        {
            exe = E2eEnvironment.FindModuleExecutable(runPath, "nginx", "nginx.exe");
            root = Path.GetDirectoryName(exe);
        }
        catch (Exception ex) when (ex is IOException or DirectoryNotFoundException or FileNotFoundException)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[诊断] 找不到 nginx.exe：{ex.Message}");
        }

        if (exe is not null && root is not null)
        {
            try
            {
                var test = await E2eEnvironment.RunProcessAsync(
                    exe, root, TimeSpan.FromSeconds(30), "-t", "-p", root).ConfigureAwait(false);
                sb.AppendLine(CultureInfo.InvariantCulture, $"[诊断] nginx -t exit={test.ExitCode}");
                sb.AppendLine(CliResult.Clip(test.All, 1500));
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"[诊断] nginx -t 没能跑完：{ex.Message}");
            }

            var errorLog = Path.Combine(root, "logs", "error.log");
            sb.AppendLine(CultureInfo.InvariantCulture, $"[诊断] {errorLog}");
            sb.AppendLine(ReadTail(errorLog));
        }

        return sb.ToString();
    }

    // 只取尾巴：nginx 的 error.log 会积累历史，前面几万行对本次故障没有解释力。
    private static string ReadTail(string path)
    {
        try
        {
            if (!File.Exists(path))
                return "（文件不存在）";

            var info = new FileInfo(path);
            if (info.Length == 0)
                return "（空文件：nginx 还没来得及写就退出了）";

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var take = (int)Math.Min(info.Length, LogTailChars);
            stream.Seek(-take, SeekOrigin.End);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"（读不到：{ex.Message}）";
        }
    }
}
