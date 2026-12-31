using System.Globalization;
using FlyEnv.Application.Logging;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.Cli;

/// <summary>
/// <c>flyenv paths</c>：把「程序会往哪里写盘」摆到用户面前（只读命令，不删任何文件）。
///
/// 存在理由：下载的 zip 解压后**不删**（留着重装/离线导入用），日志与 PID 也各自成目录，
/// 跑几轮安装+建站后用户会看到磁盘涨了却不知道哪些能删。与其写文档让人去翻，
/// 不如给一条命令把「目录、占用、可否清理」列出来。
///
/// 边界：只读。删除一律交给用户（清个人目录的风险远大于收益，见安全约束）。
/// </summary>
internal static class PathCommands
{
    // 目录清单：名字 / 用途 / 可否清理的建议（这三个字决定用户敢不敢动）。
    private static readonly (string Name, string Purpose, string Cleanup)[] Entries =
    [
        ("logs", "日志与审计（" + AuditStore.DefaultFileName + "）", "可清（建议留最新 .log）"),
        ("downloads", "下载的 zip（安装后保留，供重装/离线导入）", "可清（重装会重新下载）"),
        ("modules", "已安装模块（<module>/<version>）", "不可清（服务运行依赖）"),
        ("runtime", "PID 与运行态文件", "停服后可清"),
        ("vhost", "站点 conf 与站点日志（nginx/rewrite-conf/ssl/logs）", "不可清（站点依赖）"),
        ("shims", "环境 shim（不改进系统 PATH）", "不可清"),
    ];

    /// <summary>执行目录清单。</summary>
    /// <param name="paths">路径配置（已按 -r/--runpath 解析）。</param>
    /// <returns>退出码（0=正常）。</returns>
    public static int Run(IPathConfiguration paths)
    {
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPathsRunpath, paths.RunPath));
        // 下载目录可能已不在运行目录下（--downloads / FLYENV_DOWNLOADS / settings.json），
        // 单列一行说清「在哪、谁定的」，否则表格里的 downloads 行会让人误以为是 <runpath>/downloads。
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPathsDownloads,
            paths.DownloadsDirPath, OriginText(paths.DownloadsSource)));
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPathsHeader,
            "目录", "状态", "文件数", "占用", "说明"));

        foreach (var (name, purpose, cleanup) in Entries)
        {
            // 只算不建：用 DownloadsDirPath 而不是 DownloadsDir（后者带 Ensure，会创建目录）。
            var path = name == "downloads" ? paths.DownloadsDirPath : paths.Resolve(name);
            PrintRow(name, path, purpose + "；" + cleanup);
        }

        // 站点清单与包索引是散落在根目录的单文件，也一起报（用户容易忽略它们）。
        PrintRow("sites.json", paths.Resolve("sites.json"), "站点定义清单；不可清（删了站点就没了）", isFile: true);
        PrintRow("packages.index.json", paths.Resolve("packages.index.json"), "包索引；不可清（删了要 reconcile 重建）", isFile: true);

        // 注意用 DownloadsDirPath 而不是 paths.DownloadsDir：后者带 Ensure()（会创建目录），
        // 而本命令承诺**只读**——用户只是来看一眼，不该因此多出一个空目录。
        var parts = CountPartFiles(paths.DownloadsDirPath);
        if (parts > 0)
            Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPathsPartLeft, parts));

        // 非 ASCII 运行目录是硬坑（MySQL 起不来），这里主动提示一次（规范 FLY1601）。
        if (ContainsNonAscii(paths.RunPath))
            Console.WriteLine(CliStrings.MsgPathsNonAscii);

        Console.WriteLine(CliStrings.MsgPathsHint);
        return 0;
    }

    // 一行：名字 / 存在与否 / 文件数 / 占用 / 说明。
    private static void PrintRow(string name, string path, string note, bool isFile = false)
    {
        var exists = isFile ? File.Exists(path) : Directory.Exists(path);
        var count = exists ? (isFile ? 1 : CountEntries(path)) : 0;
        var size = exists ? (isFile ? SizeOfFile(path) : SizeOfDir(path)) : 0;
        Console.WriteLine(string.Format(CultureInfo.CurrentCulture, CliStrings.MsgPathsRow,
            name,
            exists ? CliStrings.MsgPathsPresent : CliStrings.MsgPathsAbsent,
            count.ToString(CultureInfo.InvariantCulture),
            Human(size),
            note));
    }

    private static int CountEntries(string dir)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Count();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0; // 权限/占用问题不该让清单命令失败。
        }
    }

    private static long SizeOfDir(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(SizeOfFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static long SizeOfFile(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static int CountPartFiles(string dir)
    {
        try
        {
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*.part", SearchOption.TopDirectoryOnly).Count()
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static bool ContainsNonAscii(string value)
        => value.Any(c => c > 127);

    // 下载目录来源 → 人话（用户看到 "D:/dl" 得知道是谁改的，否则会怀疑程序乱跑）。
    private static string OriginText(DownloadsDirSource source) => source switch
    {
        DownloadsDirSource.CommandLine => CliStrings.MsgPathsOriginCommandLine,
        DownloadsDirSource.Environment => CliStrings.MsgPathsOriginEnvironment,
        DownloadsDirSource.Settings => CliStrings.MsgPathsOriginSettings,
        _ => CliStrings.MsgPathsOriginDefault,
    };

    // 人类可读体积（只用于展示；K/M/G 十进制按 1024）。
    private static string Human(long bytes)
    {
        if (bytes < 1024)
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double v = bytes / 1024d;
        if (v < 1024)
            return v.ToString("F1", CultureInfo.InvariantCulture) + " KB";
        v /= 1024d;
        return v < 1024
            ? v.ToString("F1", CultureInfo.InvariantCulture) + " MB"
            : (v / 1024d).ToString("F2", CultureInfo.InvariantCulture) + " GB";
    }
}
