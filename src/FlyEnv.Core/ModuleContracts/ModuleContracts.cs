using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Core.ModuleContracts;

/// <summary>
/// 操作来源（审计/策略判定用，开发文档 A3/A9）。
/// 不同来源触发不同审计级别与策略（如 Watchdog 自动重启需记录）。
/// </summary>
public enum OperationSource
{
    /// <summary>用户显式操作（UI/CLI）。</summary>
    User,

    /// <summary>MCP 工具触发（须审计，A9）。</summary>
    Mcp,

    /// <summary>看门狗自动恢复（须审计，A9）。</summary>
    Watchdog,

    /// <summary>系统启动/配置热更等内部来源。</summary>
    System,
}

/// <summary>
/// 操作事件种类（启停/安装流的流式进度，开发文档 C1）。
/// </summary>
public enum OperationEventKind
{
    /// <summary>普通信息。</summary>
    Info,

    /// <summary>可恢复警告（降级路径）。</summary>
    Warning,

    /// <summary>不可恢复错误（终态）。</summary>
    Error,

    /// <summary>步骤开始。</summary>
    Started,

    /// <summary>步骤完成。</summary>
    Completed,
}

/// <summary>
/// 启动上下文：封装启动所需参数/环境/工作目录（开发文档 C1）。
/// 不可变；运行时按平台 Profile 投影（剥离 OperatingSystem 分支，编程规范 §10）。
/// </summary>
public sealed record StartContext
{
    /// <summary>启动参数（透传给服务进程，参数数组形式，禁 shell 拼接）。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    /// <summary>额外环境变量（键→值）。</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>工作目录（null=模块安装根）。</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>是否脱离父进程会话（守护化）。</summary>
    public bool Detached { get; init; }
}

/// <summary>
/// 操作事件：启停/安装过程中的流式进度单元（开发文档 C1）。
/// 经 IProgress 或 IPC 流式回传 UI/MCP；不可变。
/// </summary>
public sealed record OperationEvent
{
    /// <summary>步骤名（如 "download"/"extract"/"start"）。</summary>
    public string Step { get; init; } = string.Empty;

    /// <summary>事件种类。</summary>
    public OperationEventKind Kind { get; init; }

    /// <summary>人类可读消息（禁含敏感信息）。</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>进度百分比（0–100）。</summary>
    public int Progress { get; init; }

    /// <summary>事件时间戳（UTC）。</summary>
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 模块契约根接口（开发文档 C1）。
/// 所有模块（服务/安装/数据库/工具型）的统一抽象；纯抽象、无状态、无平台 API。
/// </summary>
public interface IModule
{
    /// <summary>模块标识（不可变主键）。</summary>
    ModuleFlag Flag { get; }

    /// <summary>支持的平台列表（对应 PlatformProfile）。</summary>
    IReadOnlyList<PlatformId> SupportedPlatforms { get; }

    /// <summary>
    /// 返回配置文件清单（仅路径，不读取内容）。
    /// </summary>
    /// <param name="version">已安装版本；null 表示返回模板路径。</param>
    /// <returns>配置文件路径列表。</returns>
    IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version);

    /// <summary>
    /// 返回日志文件清单（仅路径，不读取内容）。
    /// </summary>
    /// <param name="version">已安装版本；null 表示返回模板路径。</param>
    /// <returns>日志文件路径列表。</returns>
    IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version);
}

/// <summary>
/// 服务模块契约：可启停的常驻服务（开发文档 C1）。
/// 启停以 IAsyncEnumerable&lt;OperationEvent&gt; 流式回报，禁止同步阻塞（P3）。
/// </summary>
public interface IServiceModule : IModule
{
    /// <summary>
    /// 启动服务（流式回报启动进度）。
    /// </summary>
    /// <param name="version">已安装版本。</param>
    /// <param name="ctx">启动上下文（参数/环境/工作目录）。</param>
    /// <param name="ct">取消令牌（必须传播，FLY1005）。</param>
    /// <returns>启动进度事件流。</returns>
    IAsyncEnumerable<OperationEvent> StartAsync(SoftInstalled version, StartContext ctx, CancellationToken ct);

    /// <summary>
    /// 停止服务（流式回报停止进度）。
    /// </summary>
    /// <param name="version">已安装版本。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>停止进度事件流。</returns>
    IAsyncEnumerable<OperationEvent> StopAsync(SoftInstalled version, CancellationToken ct);
}

/// <summary>
/// 可安装模块契约：提供在线版本枚举与安装（开发文档 C1，P1 实现业务）。
/// </summary>
public interface IInstallableModule : IModule
{
    /// <summary>
    /// 枚举在线可安装版本（流式，逐源合并）。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>在线版本项流。</returns>
    IAsyncEnumerable<OnlineVersionItem> FetchOnlineVersionsAsync(CancellationToken ct);

    /// <summary>
    /// 安装指定版本（流式回报安装进度）。
    /// </summary>
    /// <param name="version">目标版本。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>安装进度事件流。</returns>
    IAsyncEnumerable<OperationEvent> InstallAsync(string version, CancellationToken ct);
}

/// <summary>
/// 数据库模块契约：服务模块 + 连接信息贡献（开发文档 C1）。
/// </summary>
public interface IDatabaseModule : IServiceModule
{
    /// <summary>
    /// 获取数据库连接信息（密码经 CredentialVault 注入，不在此返回明文）。
    /// </summary>
    /// <param name="v">已安装版本。</param>
    /// <returns>数据库连接信息。</returns>
    DatabaseConnectionInfo GetConnectionInfo(SoftInstalled v);
}
