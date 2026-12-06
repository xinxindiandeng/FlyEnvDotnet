using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Databases;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// MongoDB 启动前置准备：建数据目录、按模板生成 mongod.conf（对齐上游 FlyEnv）。
///
/// 官方包解压后没有可用的 dbPath，裸跑 mongod 会立刻退出——商店遍历里
/// 表现正是「启动后立即退出（进程未保持运行）」，与配置错误无法区分。
/// </summary>
public sealed class MongodbStartPreparer : IServiceStartPreparer
{
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="logger">日志。</param>
    public MongodbStartPreparer(ILogger logger) => _logger = logger;

    /// <inheritdoc />
    public ModuleFlag Flag => new("mongodb");

    /// <inheritdoc />
    public Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var port = context.Section.Ports is { Count: > 0 } ports ? ports[0] : 27017;

        try
        {
            var dataDir = MongodbConfigBootstrapper.EnsureDataDirectory(context.InstallRoot);
            var conf = MongodbConfigBootstrapper.EnsureConfigFile(context.InstallRoot, port);
            _logger.Information("MongoDB 启动准备完成：dbPath={DataDir} conf={Conf}", dataDir, conf);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(Fail(ex.Message));
        }

        return Task.FromResult(OperationResult.Ok());
    }

    private OperationResult Fail(string reason)
        => OperationResult.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode("app.service.prepareFailed"),
            Message = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                ApplicationStrings.ServicePrepareFailed, Flag.Name, reason),
        });
}
