using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Php;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// PHP 启动前置准备：首次生成 php.ini。
///
/// 官方包只有 php.ini-development 样例；没有 php.ini 时 php-cgi 能起来但一个扩展都没有，
/// phpMyAdmin 会以「mysqli 未加载」报错——看起来像 phpMyAdmin 坏了，实际是 PHP 没配。
/// </summary>
public sealed class PhpStartPreparer : IServiceStartPreparer
{
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="logger">日志。</param>
    public PhpStartPreparer(ILogger logger) => _logger = logger;

    /// <inheritdoc />
    public ModuleFlag Flag => new("php");

    /// <inheritdoc />
    public Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        if (PhpIniBootstrapper.EnsureIni(context.InstallRoot))
            _logger.Information("已生成 php.ini（基于 php.ini-development + ext/ 实际扩展）：{Root}", context.InstallRoot);

        // Windows 包用 php-cgi（不需要 php-fpm.conf）；Linux/macOS 的 php-fpm 没有配置会
        // 以 "No pool defined" 退出，必须在启动前生成一个最小可用 pool。
        if (!OperatingSystem.IsWindows())
        {
            var port = context.Section.Ports is { Count: > 0 } ports ? ports[0] : 9000;
            var config = PhpFpmBootstrapper.EnsureConfig(context.InstallRoot, port);
            _logger.Information("php-fpm 配置就绪：{Config}", config);
        }

        return Task.FromResult(OperationResult.Ok());
    }
}
