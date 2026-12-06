using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// 只补目录的启动前置准备：某些服务要求数据目录预先存在，否则拒绝启动
/// （RustFS 的 volume 参数、后续同类服务）。
/// </summary>
public sealed class EnsureDirectoryStartPreparer : IServiceStartPreparer
{
    private readonly string[] _relativeDirs;
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="flag">负责的模块名。</param>
    /// <param name="logger">日志。</param>
    /// <param name="relativeDirs">相对安装根的目录（可含多级）。</param>
    public EnsureDirectoryStartPreparer(string flag, ILogger logger, params string[] relativeDirs)
    {
        Flag = new ModuleFlag(flag);
        _logger = logger;
        _relativeDirs = relativeDirs;
    }

    /// <inheritdoc />
    public ModuleFlag Flag { get; }

    /// <inheritdoc />
    public Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        try
        {
            foreach (var rel in _relativeDirs)
            {
                var dir = Path.Combine(context.InstallRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(dir);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warning("目录准备失败 {Flag}: {Message}", Flag.Name, ex.Message);
            return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.prepareFailed"),
                Message = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    ApplicationStrings.ServicePrepareFailed, Flag.Name, ex.Message),
            }));
        }

        return Task.FromResult(OperationResult.Ok());
    }
}
