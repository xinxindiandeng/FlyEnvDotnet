using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// Caddy 系服务（caddy / frankenphp）的启动前置准备：首次生成最小 Caddyfile。
///
/// 这两个二进制在没有配置时不会"默认监听并常驻"：caddy 会尝试 80/443 的默认站点，
/// frankenphp 需要 Caddyfile 才知道 PHP 入口。商店遍历里表现为"进程启动后立即退出"。
/// 生成一个只回 "ok" 的最小站点，既能让服务真正监听，也给用户一个可编辑的起点。
/// </summary>
public sealed class CaddyfileStartPreparer : IServiceStartPreparer
{
    private readonly ModuleFlag _flag;
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="flag">模块标识（caddy / frankenphp）。</param>
    /// <param name="logger">日志。</param>
    public CaddyfileStartPreparer(string flag, ILogger logger)
    {
        _flag = new ModuleFlag(flag);
        _logger = logger;
    }

    /// <inheritdoc />
    public ModuleFlag Flag => _flag;

    /// <inheritdoc />
    public Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var path = Path.Combine(context.InstallRoot, "Caddyfile");
        if (File.Exists(path))
            return Task.FromResult(OperationResult.Ok());

        var port = context.Section.Ports is { Count: > 0 } ports ? ports[0] : 80;
        var content =
            $$"""
            {
                auto_https off
            }

            :{{port}} {
                respond "ok"
            }
            """ + System.Environment.NewLine;

        try
        {
            File.WriteAllText(path, content);
            _logger.Information("已生成最小 Caddyfile：{Path}", path);
            return Task.FromResult(OperationResult.Ok());
        }
        catch (IOException ex)
        {
            return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.prepareFailed"),
                Message = string.Format(CultureInfo.CurrentCulture,
                    ApplicationStrings.ServicePrepareFailed, Flag.Name, ex.Message),
            }));
        }
    }
}
