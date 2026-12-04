using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Databases;
using FlyEnv.Infrastructure.Execution;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// MySQL 启动前置准备：生成 my.ini，首次启动前初始化数据目录。
///
/// 官方 Windows 包解压后既没有 my.ini 也没有 data/。直接跑 mysqld.exe 会立刻退出
/// （找不到数据目录/配置），而原来的启动模板正是「binLayout[0] 裸跑」——
/// 所以 MySQL 在这条链路上从来没真正起来过。
///
/// 首次初始化用 <c>--initialize-insecure</c>：生成 root@localhost 空密码账号，
/// 随后由 my.ini 里的 init-file 在每次启动时把密码重置为默认值（见 MysqlConfigBootstrapper）。
/// </summary>
public sealed class MysqlStartPreparer : IServiceStartPreparer
{
    // 初始化在慢盘上可能远超默认 30s，单独给 300s（与桌面宿主的执行器超时一致）。
    private const int InitializeTimeoutSeconds = 300;

    private readonly ICommandExecutor _executor;
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="executor">命令执行器（用于跑 --initialize-insecure）。</param>
    /// <param name="logger">日志。</param>
    public MysqlStartPreparer(ICommandExecutor executor, ILogger logger)
    {
        _executor = executor;
        _logger = logger;
    }

    /// <inheritdoc />
    public ModuleFlag Flag => new("mysql");

    /// <inheritdoc />
    public async Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // MySQL（Windows）不能用含非 ASCII 字符的安装路径：mysqld 按 ANSI 解析自身路径与选项值，
        // 遇到中文会**静默截断**——basedir 变成「G:\」，随后报「Can't find error-message file
        // 'G:\share\english\errmsg.sys'」并退出。那条报错完全指向别处（像是包缺文件），
        // 实测把同一份二进制复制到 C:\flyenv-ascii 后立刻正常（2026-12-03）。
        // 与其让用户对着误导性日志排查，不如在这里直接说清原因与解法。
        if (ContainsNonAscii(context.InstallRoot))
        {
            _logger.Warning("MySQL 安装路径含非 ASCII 字符，无法启动：{Root}", context.InstallRoot);
            return Fail("安装路径含非 ASCII 字符（Windows 版 mysqld 会截断自身路径，导致 basedir 落到盘符根）。"
                + "请把运行目录（--runpath / FLYENV_RUNPATH）改到纯英文路径后重试。当前路径：" + context.InstallRoot);
        }

        // 端口取档案声明的第一个（未声明时用 MySQL 默认 3306）。
        var port = context.Section.Ports is { Count: > 0 } ports ? ports[0] : 3306;

        var iniPath = MysqlConfigBootstrapper.EnsureConfigFile(context.InstallRoot, port);

        if (!MysqlConfigBootstrapper.NeedsInitialize(context.InstallRoot))
        {
            // 已初始化：只确保 init-file 就位（相对路径写法，落 datadir）。
            MysqlConfigBootstrapper.EnsureInitFile(context.InstallRoot);
            return OperationResult.Ok();
        }

        // binLayout[0] 已由调用方解析过（LifecycleCoordinator 先渲染 bin 再调钩子），
        // 这里按同一规则再取一次：准备器只依赖档案，不依赖调用方传 bin。
        if (context.Section.BinLayout.Count == 0)
            return Fail("平台档案缺少 binLayout");

        var mysqld = context.Section.BinLayout[0].Replace("{root}", context.InstallRoot, StringComparison.OrdinalIgnoreCase);

        _logger.Information("首次初始化 MySQL 数据目录（{Root}）…", context.InstallRoot);

        // 参数顺序有硬要求：--defaults-file 必须是第一个，否则 mysqld 先读默认位置再忽略它。
        // 不再传 basedir/datadir：mysqld 对含非 ASCII 的**选项值**同样会截断（实测 --basedir 被
        // 静默忽略），而它从自身 exe 路径推导的默认 basedir/datadir 是对的（走 Unicode API）。
        string[] arguments = ["--defaults-file=" + iniPath, "--initialize-insecure", "--console"];
        var result = await _executor.RunAsync(new CommandRequest
        {
            FileName = mysqld,
            Arguments = arguments,
            WorkingDirectory = context.InstallRoot,
            TimeoutSeconds = InitializeTimeoutSeconds,
        }, ct).ConfigureAwait(false);

        if (result.TimedOut)
            return Fail(string.Format(CultureInfo.CurrentCulture, "初始化超时（>{0}s）", InitializeTimeoutSeconds));

        // 不信退出码：mysqld 在选项解析失败时也可能返回 0（实测 8.4.13）。
        // 唯一可靠判据是 data/mysql/ 是否真的出现。
        if (result.ExitCode != 0 || !MysqlConfigBootstrapper.IsInitialized(context.InstallRoot))
        {
            var output = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
            return OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.initializeFailed"),
                Message = string.Format(CultureInfo.CurrentCulture,
                    ApplicationStrings.ServiceInitializeFailed, Flag.Name, result.ExitCode, Truncate(output)),
            });
        }

        _logger.Information("MySQL 数据目录初始化完成：{Root}", context.InstallRoot);

        // 初始化结束后才写 init-file（它要落在数据目录里，初始化前该目录还不存在）。
        MysqlConfigBootstrapper.EnsureInitFile(context.InstallRoot);
        return OperationResult.Ok();
    }

    // 判据：路径里是否含非 ASCII 字符（中文/emoji 等）。mysqld 的 ANSI 路径处理遇到它们会截断。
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

    // 错误信息里只留尾部（mysqld 的 [ERROR] 行通常在最后），避免把整段日志塞进界面。
    private static string Truncate(string output)
    {
        const int max = 600;
        return output.Length <= max ? output : "…" + output[^max..];
    }
}
