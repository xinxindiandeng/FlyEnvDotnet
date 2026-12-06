using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Sites;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// nginx 启动前置准备：确保 conf/nginx.conf 的 http 块里 include 了 vhost 目录。
///
/// 不这么做的后果是「站点创建成功、访问不到」：SiteCoordinator 把站点写到
/// {vhost}/nginx/{name}.conf，而官方包自带的主配置里没有任何 vhost include。
/// </summary>
public sealed class NginxStartPreparer : IServiceStartPreparer
{
    private readonly string _vhostRoot;
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="vhostRoot">vhost 根目录（与 SiteCoordinator 同一个；其下 nginx/ 子目录放站点 conf）。</param>
    /// <param name="logger">日志。</param>
    public NginxStartPreparer(string vhostRoot, ILogger logger)
    {
        _vhostRoot = vhostRoot;
        _logger = logger;
    }

    /// <inheritdoc />
    public ModuleFlag Flag => new("nginx");

    /// <inheritdoc />
    public Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        // Windows 版 nginx 用 ANSI（CreateFileA）打开路径：安装目录/vhost 目录含中文时进程一启动就退出，
        // 而且来不及写 error.log（用户只看到"启动后立即退出"）。这里提前给出可操作的失败原因。
        if (context.InstallRoot.Any(c => c > 127) || _vhostRoot.Any(c => c > 127))
        {
            return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.prepareFailed"),
                Message = string.Format(CultureInfo.CurrentCulture,
                    ApplicationStrings.ServicePrepareFailed, Flag.Name,
                    "安装路径含非 ASCII 字符（如中文），Windows 版 nginx 无法启动；请把程序放到纯英文路径（如 C:\\FlyEnv）"),
            }));
        }

        var confPath = Path.Combine(context.InstallRoot, "conf", "nginx.conf");
        if (!File.Exists(confPath))
        {
            // 包不完整（没有主配置）：如实失败，而不是让 nginx 用编译期默认值跑起来。
            return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.prepareFailed"),
                Message = string.Format(CultureInfo.CurrentCulture,
                    ApplicationStrings.ServicePrepareFailed, Flag.Name, "缺少 conf/nginx.conf"),
            }));
        }

        // 官方包通常带 logs/ 与 temp/，但某些重打包会去掉空目录；nginx 在启动阶段
        // 打不开 error.log/pid 就直接退出，报错还没来得及写进日志文件。
        Directory.CreateDirectory(Path.Combine(context.InstallRoot, "logs"));
        Directory.CreateDirectory(Path.Combine(context.InstallRoot, "temp"));

        var vhostDir = Path.Combine(_vhostRoot, "nginx");
        Directory.CreateDirectory(vhostDir);

        var original = File.ReadAllText(confPath);
        var (text, outcome, removedDirs) = NginxBaseConfig.EnsureVhostInclude(original, vhostDir);

        switch (outcome)
        {
            case NginxBaseConfig.Outcome.Injected:
                File.WriteAllText(confPath, text);
                _logger.Information("已在 nginx.conf 注入 vhost include：{Dir}", vhostDir);
                break;
            case NginxBaseConfig.Outcome.Replaced:
                // 换过运行目录（runpath）就会走到这里：旧的 include 指向上一处运行目录，
                // 若留着会同时加载两边站点（重复 server_name）或指向已删除目录。
                File.WriteAllText(confPath, text);
                _logger.Information(
                    "已把 nginx.conf 的 vhost include 切换到 {Dir}，移除旧行：{Old}",
                    vhostDir, string.Join("; ", removedDirs));
                break;
            case NginxBaseConfig.Outcome.AlreadyPresent:
                break;
            case NginxBaseConfig.Outcome.NoHttpBlock:
                return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
                {
                    Code = new ErrorCode("app.service.prepareFailed"),
                    Message = string.Format(CultureInfo.CurrentCulture,
                        ApplicationStrings.ServicePrepareFailed, Flag.Name,
                        "conf/nginx.conf 里找不到 http 块，无法注入 vhost include"),
                }));
        }

        return Task.FromResult(OperationResult.Ok());
    }
}
