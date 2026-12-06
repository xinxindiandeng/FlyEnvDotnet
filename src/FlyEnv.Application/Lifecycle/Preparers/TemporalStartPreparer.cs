using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using Serilog;

namespace FlyEnv.Application.Lifecycle.Preparers;

/// <summary>
/// Temporal 启动前置准备：生成单机 SQLite 配置（对齐上游 FlyEnv 的 buildServerYaml）。
///
/// 发行包里的 config/development-sqlite.yaml 用的是相对库名，落盘位置取决于工作目录；
/// 而且不同版本该文件差异不小。这里按上游做法自己写一份：数据目录固定到安装根 data/，
/// 前端端口固定 7233/7243，schema 自动初始化——每次启动都是同一个可复现环境。
///
/// 只在文件缺失时生成：用户改过的配置不覆盖（契约要求幂等且不破坏用户配置）。
/// </summary>
public sealed class TemporalStartPreparer : IServiceStartPreparer
{
    private const string ConfigRelPath = "config/temporal-server.yaml";
    private const string DataRelPath = "data";

    private readonly ILogger _logger;

    /// <summary>构造准备器。</summary>
    /// <param name="logger">日志。</param>
    public TemporalStartPreparer(ILogger logger) => _logger = logger;

    /// <inheritdoc />
    public ModuleFlag Flag => new("temporal");

    /// <inheritdoc />
    public Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var root = context.InstallRoot;
        var dataDir = Path.Combine(root, DataRelPath);
        var configFile = Path.Combine(root, ConfigRelPath);

        try
        {
            Directory.CreateDirectory(dataDir);
            if (!File.Exists(configFile))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(configFile)!);
                File.WriteAllText(configFile, BuildServerYaml(dataDir));
                _logger.Information("Temporal 配置已生成：{Config}（数据目录 {DataDir}）", configFile, dataDir);
            }
            else
            {
                _logger.Debug("Temporal 配置已存在，保留用户配置：{Config}", configFile);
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

    // YAML 双引号标量里反斜杠是转义符，路径统一写正斜杠。
    private static string BuildServerYaml(string dataDir)
    {
        var dir = dataDir.Replace('\\', '/');
        return $"""
            log:
              stdout: true
              level: info
            persistence:
              defaultStore: sqlite-default
              visibilityStore: sqlite-visibility
              numHistoryShards: 4
              datastores:
                sqlite-default:
                  sql:
                    pluginName: "sqlite"
                    databaseName: "{dir}/default.db"
                    connectAddr: "localhost"
                    connectProtocol: "tcp"
                    connectAttributes:
                      cache: "private"
                      setup: true
                sqlite-visibility:
                  sql:
                    pluginName: "sqlite"
                    databaseName: "{dir}/visibility.db"
                    connectAddr: "localhost"
                    connectProtocol: "tcp"
                    connectAttributes:
                      cache: "private"
                      setup: true
            global:
              membership:
                maxJoinDuration: 30s
                broadcastAddress: "127.0.0.1"
              pprof:
                port: 7936
            services:
              frontend:
                rpc:
                  grpcPort: 7233
                  membershipPort: 6933
                  bindOnIP: '127.0.0.1'
                  httpPort: 7243
              matching:
                rpc:
                  grpcPort: 7235
                  membershipPort: 6935
                  bindOnLocalHost: true
              history:
                rpc:
                  grpcPort: 7234
                  membershipPort: 6934
                  bindOnLocalHost: true
              worker:
                rpc:
                  membershipPort: 6939
            clusterMetadata:
              enableGlobalNamespace: false
              failoverVersionIncrement: 10
              masterClusterName: "active"
              currentClusterName: "active"
              clusterInformation:
                active:
                  enabled: true
                  initialFailoverVersion: 1
                  rpcName: "frontend"
                  rpcAddress: "127.0.0.1:7233"
                  httpAddress: "127.0.0.1:7243"
            dcRedirectionPolicy:
              policy: "noop"
            """;
    }
}
