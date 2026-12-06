using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Databases;
using FlyEnv.Infrastructure.Execution;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// MariaDB 启动前置准备：生成 my.cnf，首次启动前用 mariadb-install-db 初始化数据目录
/// （对齐上游 FlyEnv 的 Mariadb 模块）。
///
/// 与 MySQL 同形：包解压后没有配置、没有 data/，裸跑 mariadbd 立即退出。
/// 初始化在慢盘上可能远超默认 30s，单独给 300s。
/// </summary>
public sealed class MariadbStartPreparer : IServiceStartPreparer
{
    private const int InitializeTimeoutSeconds = 300;

    // 上游按这两个名字找初始化工具：新版叫 mariadb-install-db，旧包仍带 mysql_install_db。
    private static readonly string[] InstallDbNames =
        OperatingSystem.IsWindows()
            ? ["mariadb-install-db.exe", "mysql_install_db.exe"]
            : ["mariadb-install-db", "mysql_install_db"];

    private readonly ICommandExecutor _executor;
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="executor">命令执行器（用于跑 install-db）。</param>
    /// <param name="logger">日志。</param>
    public MariadbStartPreparer(ICommandExecutor executor, ILogger logger)
    {
        _executor = executor;
        _logger = logger;
    }

    /// <inheritdoc />
    public ModuleFlag Flag => new("mariadb");

    /// <inheritdoc />
    public async Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // 与 MySQL 同一判据（mariadbd 共用 mysqld 的 ANSI 选项解析）：非 ASCII 安装路径会被
        // 静默截断，报错却指向「找不到消息文件」，与本问题毫无关系。前移到启动前说清楚。
        if (ContainsNonAscii(context.InstallRoot))
        {
            _logger.Warning("MariaDB 安装路径含非 ASCII 字符，无法启动：{Root}", context.InstallRoot);
            return Fail("安装路径含非 ASCII 字符（mariadbd 会截断自身路径，导致数据目录解析到别处）。"
                + "请把运行目录（--runpath / FLYENV_RUNPATH）改到纯英文路径后重试。当前路径：" + context.InstallRoot);
        }

        var port = context.Section.Ports is { Count: > 0 } ports ? ports[0] : 3306;
        string conf;
        try
        {
            conf = MariadbConfigBootstrapper.EnsureConfigFile(context.InstallRoot, port);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(ex.Message);
        }

        if (!MariadbConfigBootstrapper.NeedsInitialize(context.InstallRoot))
            return OperationResult.Ok();

        if (context.Section.BinLayout.Count == 0)
            return Fail("平台档案缺少 binLayout");

        var bin = ServiceBinPath
            .RenderExisting(context.InstallRoot, context.Section.BinLayout)
            ?? ServiceBinPath.RenderSingle(context.InstallRoot, context.Section.BinLayout[0]);
        if (string.IsNullOrWhiteSpace(bin))
            return Fail("平台档案 binLayout 渲染结果为空");

        var binDir = Path.GetDirectoryName(bin)!;
        var installDb = InstallDbNames
            .Select(name => Path.Combine(binDir, name))
            .FirstOrDefault(File.Exists);
        if (installDb is null)
            return Fail($"安装目录缺少初始化工具（期望其一：{string.Join(" | ", InstallDbNames)}）");

        var dataDir = Path.Combine(context.InstallRoot, MariadbConfigBootstrapper.DataDirectoryName);
        Directory.CreateDirectory(dataDir);

        _logger.Information("首次初始化 MariaDB 数据目录（{Root}）…", context.InstallRoot);

        // Windows 与 Unix 的 install-db 参数不同（上游实测）：
        // Unix 版必须显式给 --basedir 才能找到 share/english 等资源；
        // Windows 版只认 --config。两者都不接受含引号的参数值（ArgumentList 已保证边界）。
        string[] arguments = OperatingSystem.IsWindows()
            ? ["--datadir=" + dataDir, "--config=" + conf]
            : ["--datadir=" + dataDir, "--basedir=" + context.InstallRoot, "--defaults-file=" + conf];

        var result = await _executor.RunAsync(new CommandRequest
        {
            FileName = installDb,
            Arguments = arguments,
            // 从 bin 目录执行：Windows 版按 exe 所在目录查找同目录 DLL。
            WorkingDirectory = binDir,
            TimeoutSeconds = InitializeTimeoutSeconds,
        }, ct).ConfigureAwait(false);

        if (result.TimedOut)
            return Fail(string.Format(CultureInfo.CurrentCulture, "初始化超时（>{0}s）", InitializeTimeoutSeconds));

        // 不信退出码：判据必须是 data/mysql 真的出现（与 MySQL 同一条教训）。
        if (result.ExitCode != 0 || !MariadbConfigBootstrapper.IsInitialized(context.InstallRoot))
        {
            var output = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
            return OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.initializeFailed"),
                Message = string.Format(CultureInfo.CurrentCulture,
                    ApplicationStrings.ServiceInitializeFailed, Flag.Name, result.ExitCode, Truncate(output)),
            });
        }

        _logger.Information("MariaDB 数据目录初始化完成：{Root}", context.InstallRoot);
        return OperationResult.Ok();
    }

    private static bool ContainsNonAscii(string path)
    {
        foreach (var ch in path)
        {
            if (ch > 127)
                return true;
        }
        return false;
    }

    private OperationResult Fail(string reason)
        => OperationResult.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode("app.service.prepareFailed"),
            Message = string.Format(CultureInfo.CurrentCulture,
                ApplicationStrings.ServicePrepareFailed, Flag.Name, reason),
        });

    private static string Truncate(string output)
    {
        const int max = 600;
        return output.Length <= max ? output : "…" + output[^max..];
    }
}
