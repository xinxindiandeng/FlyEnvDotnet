using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// PostgreSQL 启动前置准备：首次 initdb 初始化数据目录。
///
/// 官方包解压后没有 data/；直接启动 postgres 会以
/// "could not access directory .../data: No such file or directory" 退出。
/// 这一步只在 PG_VERSION 不存在时执行，之后完全幂等。
/// </summary>
public sealed class PostgresStartPreparer : IServiceStartPreparer
{
    private const int InitializeTimeoutSeconds = 300;

    private readonly ICommandExecutor _executor;
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="executor">命令执行器（跑 initdb）。</param>
    /// <param name="logger">日志。</param>
    public PostgresStartPreparer(ICommandExecutor executor, ILogger logger)
    {
        _executor = executor;
        _logger = logger;
    }

    /// <inheritdoc />
    public ModuleFlag Flag => new("postgresql");

    /// <inheritdoc />
    public async Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        // binLayout 可能是多候选；取真实存在的 pg_ctl，再由它定位同目录的 initdb。
        var pgCtl = ServiceBinPath.RenderExisting(context.InstallRoot, context.Section.BinLayout);
        if (string.IsNullOrWhiteSpace(pgCtl))
            return Fail("找不到已安装的 pg_ctl（binLayout 与实际布局不一致）");

        var binDir = Path.GetDirectoryName(pgCtl)!;
        var pgRoot = Path.GetDirectoryName(binDir)!;
        var dataDir = Path.Combine(pgRoot, "data");
        var initDb = Path.Combine(binDir, OperatingSystem.IsWindows() ? "initdb.exe" : "initdb");
        if (!File.Exists(initDb))
            return Fail("缺少 initdb（包不完整）");

        Directory.CreateDirectory(Path.Combine(pgRoot, "var", "run"));

        if (File.Exists(Path.Combine(dataDir, "PG_VERSION")))
            return OperationResult.Ok();

        _logger.Information("首次初始化 PostgreSQL 数据目录：{Data}", dataDir);
        try
        {
            Directory.CreateDirectory(dataDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail("无法创建数据目录：" + ex.Message);
        }

        // -A trust 只用于本机开发实例（127.0.0.1），避免用户第一次连接就被密码挡住。
        // --no-locale 避开 runner/开发机上 locale 缺失导致的 initdb 失败。
        var result = await _executor.RunAsync(new CommandRequest
        {
            FileName = initDb,
            Arguments = ["-D", dataDir, "-U", "postgres", "-A", "trust", "-E", "UTF8", "--no-locale"],
            WorkingDirectory = context.InstallRoot,
            TimeoutSeconds = InitializeTimeoutSeconds,
        }, ct).ConfigureAwait(false);

        if (result.TimedOut)
            return Fail(string.Format(CultureInfo.CurrentCulture, "initdb 超时（>{0}s）", InitializeTimeoutSeconds));

        if (result.ExitCode != 0 || !File.Exists(Path.Combine(dataDir, "PG_VERSION")))
        {
            var output = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
            return Fail(string.Format(CultureInfo.CurrentCulture,
                "initdb 失败（exit {0}）：{1}", result.ExitCode, Truncate(output)));
        }

        _logger.Information("PostgreSQL 数据目录初始化完成：{Data}", dataDir);
        return OperationResult.Ok();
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
