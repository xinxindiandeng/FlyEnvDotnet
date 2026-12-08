using System.Globalization;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Network;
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
    // 官方包自带的默认 server 会监听的端口：80 一定有，部分重打包带 443。
    // 只在这几个端口上做「能不能绑」的判定 —— 用户自己的站点端口由用户负责，不去替他做主。
    private static readonly int[] PackageDefaultPorts = [80, 443];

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

        if (outcome == NginxBaseConfig.Outcome.NoHttpBlock)
        {
            return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.prepareFailed"),
                Message = string.Format(CultureInfo.CurrentCulture,
                    ApplicationStrings.ServicePrepareFailed, Flag.Name,
                    "conf/nginx.conf 里找不到 http 块，无法注入 vhost include"),
            }));
        }

        // 包内自带的默认 server 写死了 listen 80：这台机器的 80 绑不上时，nginx 会整体起不来
        // （[emerg] bind() 10013），用户自己站点在 8080 也一起不可用。这里先探测再决定要不要注释掉。
        var unbindable = PackageDefaultPorts.Where(port => !PortProbe.CanListen(port)).ToList();
        var (finalText, disabledPorts) = NginxBaseConfig.NeutralizeUnbindableServers(text, unbindable);
        if (disabledPorts.Count > 0)
        {
            _logger.Warning(
                "已注释 nginx.conf 里监听 {Ports} 的默认 server 块：本机这些端口绑不上，" +
                "留着会让 nginx 整体启动失败（用户站点随之不可用）",
                string.Join(",", disabledPorts));
        }

        if (!string.Equals(finalText, original, StringComparison.Ordinal))
            File.WriteAllText(confPath, finalText);

        if (outcome == NginxBaseConfig.Outcome.Injected)
            _logger.Information("已在 nginx.conf 注入 vhost include：{Dir}", vhostDir);
        else if (outcome == NginxBaseConfig.Outcome.Replaced)
            _logger.Information(
                "已把 nginx.conf 的 vhost include 切换到 {Dir}，移除旧行：{Old}",
                vhostDir, string.Join("; ", removedDirs));

        return Task.FromResult(OperationResult.Ok());
    }
}
