using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// Elasticsearch 启动前置准备：自愈两类「自动配置状态不一致」，否则每次启动都死在 SSLService
/// （报错完全看不出根因）。
///
/// 1) **首次启动被中断**：官方包首次启动会做安全自动配置（生成证书、写入 xpack.security.*），
///    耗时约 1~2 分钟。若用户在此期间停止服务（或断电），elasticsearch.yml 会留下只写了一半的
///    尾巴——有 keystore.secure_password、却没有 xpack.security.enabled，之后每次启动都失败。
///    自动生成的块总是以固定注释行开头、追加在文件末尾；截掉该块即可让 ES 重新完成自动配置。
///
/// 2) **重新解压覆盖**：安装/升级同版本会再次解压，把 elasticsearch.yml 覆盖回发行版原样，
///    但上一轮自动生成的 <c>elasticsearch.keystore</c> 与 <c>certs/</c> 还留在目录里。
///    "新 yml + 旧密钥"同样是不一致状态：ES 会把缺 ssl.enabled 的旧密钥当配置错误。
///    检测到「yml 完全没有 xpack 配置，却存在 keystore+certs 这对生成物」时整对删除，
///    下次启动重新生成。
///
/// 健康配置（yml 里有 xpack 配置）一律不动。
/// </summary>
public sealed class ElasticsearchStartPreparer : IServiceStartPreparer
{
    /// <summary>自动配置块的起始标记（ES 自身写出，日期随生成时间变化）。</summary>
    private const string AutoConfigMarker = "# generated to configure Elasticsearch security features";

    private const string ConfigFile = "config/elasticsearch.yml";
    private const string KeystoreFile = "config/elasticsearch.keystore";
    private const string CertsDir = "config/certs";

    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="logger">日志。</param>
    public ElasticsearchStartPreparer(ILogger logger) => _logger = logger;

    /// <inheritdoc />
    public ModuleFlag Flag => new("elasticsearch");

    /// <inheritdoc />
    public Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var root = context.InstallRoot;
        var path = Path.Combine(root, ConfigFile);

        try
        {
            if (!File.Exists(path))
                return Task.FromResult(OperationResult.Ok());

            var text = File.ReadAllText(path);

            // 情形 1：半写的自动配置块（yml 里出现 secure_password = 自动配置未完成）。
            // 健康：完成后的 yml 只有 keystore.path 指向证书，安全口令只存在于 elasticsearch.keystore。
            var marker = text.IndexOf(AutoConfigMarker, StringComparison.Ordinal);
            if (marker >= 0 && text.Contains("secure_password", StringComparison.Ordinal))
            {
                // 保留用户/发行版原有内容，截掉半写的自动配置尾巴。
                File.WriteAllText(path, text[..marker].TrimEnd() + "\n");
                _logger.Warning(
                    "Elasticsearch 安全自动配置上次未完成（首次启动被中断），已截掉残缺配置块，下次启动将重新生成");
                return Task.FromResult(OperationResult.Ok());
            }

            // 情形 2：yml 被重新解压覆盖回原样，但上一轮的密钥/证书还在（新 yml + 旧密钥）。
            // 二者必须成对重置，否则 ES 校验 ssl 配置时直接崩。
            // 只能用「未注释的 xpack 键」判断：发行版 yml 的注释里也提到 xpack。
            if (!HasActiveXpackSetting(text)
                && File.Exists(Path.Combine(root, KeystoreFile))
                && Directory.Exists(Path.Combine(root, CertsDir)))
            {
                File.Delete(Path.Combine(root, KeystoreFile));
                Directory.Delete(Path.Combine(root, CertsDir), recursive: true);
                _logger.Warning(
                    "Elasticsearch 配置被覆盖但自动生成的密钥/证书残留（重复解压），已清除，下次启动将重新生成");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(OperationResult.Fail(new ErrorEnvelope
            {
                Code = new ErrorCode("app.service.prepareFailed"),
                Message = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    ApplicationStrings.ServicePrepareFailed, Flag.Name, ex.Message),
            }));
        }

        return Task.FromResult(OperationResult.Ok());
    }

    // 是否存在「生效的」xpack 配置（注释行不算）：发行版 yml 注释里也写着 xpack.security.enabled。
    private static bool HasActiveXpackSetting(string yml)
    {
        foreach (var line in yml.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length > 0 && trimmed[0] != '#' && trimmed.Contains("xpack.", StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
