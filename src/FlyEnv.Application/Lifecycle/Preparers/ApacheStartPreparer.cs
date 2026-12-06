using System.Globalization;
using System.Text.RegularExpressions;
using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// Apache 启动前置准备：把 httpd.conf 里写死的 ServerRoot 改到实际安装目录。
///
/// Apache 官方/第三方包的主配置通常写着 <c>Define SRVROOT "C:/Apache24"</c>
/// （Linux 源码包则是 <c>ServerRoot "/usr/local/apache2"</c>）。命令行 <c>-d</c>
/// 会被配置里的 <c>ServerRoot</c> 指令覆盖，而那个目录在用户机器上并不存在，
/// 启动时直接报 <c>ServerRoot must be a valid directory</c> 并退出。
/// 这正是商店遍历里 apache "启动后立即退出" 的根因。
/// </summary>
public sealed partial class ApacheStartPreparer : IServiceStartPreparer
{
    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="logger">日志。</param>
    public ApacheStartPreparer(ILogger logger) => _logger = logger;

    /// <inheritdoc />
    public ModuleFlag Flag => new("apache");

    /// <inheritdoc />
    public Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        // binLayout 的第一条真实入口决定 Apache 根：bin 的上一级。
        var httpd = ServiceBinPath.RenderExisting(context.InstallRoot, context.Section.BinLayout);
        if (string.IsNullOrWhiteSpace(httpd))
            return Task.FromResult(Fail("找不到已安装的 httpd（binLayout 与实际布局不一致）"));

        var binDir = Path.GetDirectoryName(httpd);
        var apacheRoot = string.IsNullOrEmpty(binDir) ? null : Path.GetDirectoryName(binDir);
        if (string.IsNullOrEmpty(apacheRoot))
            return Task.FromResult(Fail("无法从 httpd 路径定位安装根"));

        var confPath = Path.Combine(apacheRoot, "conf", "httpd.conf");
        if (!File.Exists(confPath))
        {
            return Task.FromResult(Fail(
                "缺少 conf/httpd.conf（实际布局：" + ServiceBinPath.DescribeLayout(context.InstallRoot) + "）"));
        }

        // PidFile / ErrorLog / CustomLog 默认都相对 ServerRoot 的 logs/。
        Directory.CreateDirectory(Path.Combine(apacheRoot, "logs"));

        var rootForConf = apacheRoot.Replace('\\', '/');
        var original = File.ReadAllText(confPath);
        var updated = SrvRootDefineRegex().Replace(
            original, m => m.Groups[1].Value + "\"" + rootForConf + "\"");
        updated = ServerRootRegex().Replace(
            updated, m => m.Groups[1].Value + "\"" + rootForConf + "\"");

        if (!string.Equals(updated, original, StringComparison.Ordinal))
        {
            File.WriteAllText(confPath, updated);
            _logger.Information("已把 Apache ServerRoot 改写为 {Root}：{Conf}", rootForConf, confPath);
        }

        return Task.FromResult(OperationResult.Ok());
    }

    private OperationResult Fail(string reason)
        => OperationResult.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode("app.service.prepareFailed"),
            Message = string.Format(CultureInfo.CurrentCulture,
                ApplicationStrings.ServicePrepareFailed, Flag.Name, reason),
        });

    // 只匹配行首指令，保留缩进与指令名，只换引号里的路径。
    [GeneratedRegex("""(?m)^(\s*Define\s+SRVROOT\s+)["'][^"']*["']""")]
    private static partial Regex SrvRootDefineRegex();

    [GeneratedRegex("""(?m)^(\s*ServerRoot\s+)["'][^"']*["']""")]
    private static partial Regex ServerRootRegex();
}
