namespace FlyEnv.Infrastructure.Privileges;

/// <summary>
/// 平台档案 <c>privileges</c> 字段的受控词表。
/// </summary>
/// <remarks>
/// 该字段此前只是"占位声明"（全仓为 null），本文件把它变成**有消费者的数据**：
/// <see cref="NetBindPrivileged"/> 表示模块默认端口落在特权区间，
/// 由 <see cref="LinuxPortPrivilegeProbe"/> 在启动前判定当前身份能否绑定。
/// <para>
/// 为什么要有词表而不是自由字符串：契约测试要能判定"这个值合不合法"，
/// 自由字符串会让拼写错误（<c>net.bind.privilege</c>）静默变成"无需特权"，
/// 于是问题推迟到服务秒退时才暴露——那是最难查的一类故障。
/// </para>
/// </remarks>
public static class PrivilegeTokens
{
    /// <summary>需要管理员身份（Windows 语义：UAC 提权后执行）。</summary>
    public const string Admin = "admin";

    /// <summary>
    /// 需要绑定特权端口（Unix 语义：端口号小于 <c>net.ipv4.ip_unprivileged_port_start</c>，
    /// 默认 1024）。满足条件的三条合法路径见 <see cref="LinuxPortPrivilegeProbe"/>。
    /// </summary>
    public const string NetBindPrivileged = "net.bind.privileged";

    /// <summary>全部已知令牌（契约测试据此校验档案）。</summary>
    public static IReadOnlyList<string> All { get; } = [Admin, NetBindPrivileged];

    /// <summary>判定令牌是否在词表内（null / 空串视为"未声明"，不算非法）。</summary>
    /// <param name="token">档案里的原始值。</param>
    /// <returns>true=合法或未声明。</returns>
    public static bool IsKnownOrEmpty(string? token)
        => string.IsNullOrWhiteSpace(token)
           || All.Contains(token.Trim(), StringComparer.Ordinal);

    /// <summary>判定逗号/分号分隔的多令牌声明里是否包含指定令牌（大小写不敏感）。</summary>
    /// <param name="declaration">档案里的原始值（如 <c>"admin,net.bind.privileged"</c>）。</param>
    /// <param name="token">目标令牌。</param>
    /// <returns>true=包含。</returns>
    public static bool Has(string? declaration, string token)
    {
        if (string.IsNullOrWhiteSpace(declaration))
            return false;
        foreach (var part in declaration.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(part, token, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

/// <summary>端口特权判定结论。</summary>
public enum PortPrivilegeState
{
    /// <summary>不需要特权端口（或该端口在本机普通用户即可绑定）。</summary>
    NotRequired,

    /// <summary>需要特权端口，且当前身份已满足（root / 文件能力 / sysctl 已放宽）。</summary>
    AlreadyPermitted,

    /// <summary>需要特权端口，但当前身份不满足——必须一次性授权后才能启动。</summary>
    NeedsGrant,

    /// <summary>非 Linux：不做判定，保持既有行为（见 <see cref="LinuxPortPrivilegeProbe"/> 注释）。</summary>
    Unsupported,
}

/// <summary>判定原因（机器可读，便于测试断言与 UI 分支，不靠匹配文案）。</summary>
public enum PortPrivilegeReason
{
    /// <summary>未判定。</summary>
    None,

    /// <summary>当前系统不是 Linux。</summary>
    NotLinux,

    /// <summary>声明的端口里没有落在特权区间的。</summary>
    NoPrivilegedPort,

    /// <summary>真实 root（不是用户命名空间里的伪 root）。</summary>
    RunningAsRoot,

    /// <summary>目标可执行文件带 <c>cap_net_bind_service</c> 有效位。</summary>
    FileCapabilityPresent,

    /// <summary>缺少文件能力，且当前不是 root。</summary>
    MissingCapability,

    /// <summary>可执行文件路径为空或不存在，无法读取能力位。</summary>
    BinaryUnreadable,
}

/// <summary>
/// 端口特权判定结果（不可变）。
/// </summary>
public sealed record PortPrivilegeDecision
{
    /// <summary>默认的特权端口分界线（<c>net.ipv4.ip_unprivileged_port_start</c> 的内核默认值）。</summary>
    public const int DefaultUnprivilegedPortStart = 1024;

    /// <summary>结论状态。</summary>
    public PortPrivilegeState State { get; init; } = PortPrivilegeState.Unsupported;

    /// <summary>结论原因。</summary>
    public PortPrivilegeReason Reason { get; init; } = PortPrivilegeReason.None;

    /// <summary>落在特权区间内的声明端口（升序去重）。</summary>
    public IReadOnlyList<int> PrivilegedPorts { get; init; } = Array.Empty<int>();

    /// <summary>被判定为需要特权的可执行文件（用于生成授权命令）。</summary>
    public string? BinaryPath { get; init; }

    /// <summary>本机实际读到的特权分界线（读不到时为默认 1024）。</summary>
    public int UnprivilegedPortStart { get; init; } = DefaultUnprivilegedPortStart;

    /// <summary>可直接交给用户执行的一次性授权命令（仅 <see cref="PortPrivilegeState.NeedsGrant"/> 时有值）。</summary>
    public string? SuggestedCommand { get; init; }

    /// <summary>人读说明（日志/UI 用；不参与分支判断）。</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>是否允许继续启动。</summary>
    public bool CanStart => State != PortPrivilegeState.NeedsGrant;
}

/// <summary>授权/撤销动作结果。</summary>
public sealed record PrivilegeActionResult
{
    /// <summary>是否成功。</summary>
    public bool Succeeded { get; init; }

    /// <summary>说明（失败原因或成功摘要）。</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>需要用户手动执行时的命令（权限不足时给出）。</summary>
    public string? SuggestedCommand { get; init; }

    /// <summary>成功结果。</summary>
    /// <param name="detail">摘要。</param>
    /// <returns>结果。</returns>
    public static PrivilegeActionResult Ok(string detail) => new() { Succeeded = true, Detail = detail };

    /// <summary>失败结果。</summary>
    /// <param name="detail">失败原因。</param>
    /// <param name="suggestedCommand">需要用户手动执行的命令。</param>
    /// <returns>结果。</returns>
    public static PrivilegeActionResult Fail(string detail, string? suggestedCommand = null)
        => new() { Succeeded = false, Detail = detail, SuggestedCommand = suggestedCommand };
}

/// <summary>
/// 端口特权探针：判定「当前身份能否绑定档案声明的端口」，并提供一次性授权/撤销。
/// </summary>
/// <remarks>
/// 为什么把它做成契约而不是直接写进协调器：
/// 判定依赖三样外部事实（sysctl 值、文件能力位、真实 euid），
/// 三者在 CI / 容器 / 桌面三种环境下表现不同；抽成契约后可以用纯函数覆盖全部分支，
/// 不必在真实 root 与真实 setcap 之间来回切换（那在测试里既慢又不可重复）。
/// </remarks>
public interface IPortPrivilegeProbe
{
    /// <summary>评估当前身份能否绑定声明的端口（无副作用：只读 sysctl 与文件能力位，不试绑定）。</summary>
    /// <param name="declaredPorts">档案声明的端口（可空）。</param>
    /// <param name="binaryPath">将被执行的可执行文件全路径（可空；空则无法判定能力位）。</param>
    /// <returns>判定结果。</returns>
    PortPrivilegeDecision Evaluate(IReadOnlyList<int>? declaredPorts, string? binaryPath);

    /// <summary>授予 <c>cap_net_bind_service</c> 文件能力（等价 <c>setcap cap_net_bind_service=+ep</c>）。</summary>
    /// <param name="binaryPath">可执行文件全路径。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>结果；权限不足时 <see cref="PrivilegeActionResult.SuggestedCommand"/> 给出需手动执行的命令。</returns>
    Task<PrivilegeActionResult> GrantAsync(string binaryPath, CancellationToken ct);

    /// <summary>撤销文件能力（等价 <c>setcap -r</c>）。</summary>
    /// <param name="binaryPath">可执行文件全路径。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PrivilegeActionResult> RevokeAsync(string binaryPath, CancellationToken ct);
}

/// <summary>
/// 不做任何判定的探针（Windows / macOS / 测试）：恒返回 <see cref="PortPrivilegeState.Unsupported"/>，
/// 授权与撤销直接返回可读失败而不抛——调用方不该为平台差异写 try/catch。
/// </summary>
public sealed class NullPortPrivilegeProbe : IPortPrivilegeProbe
{
    /// <inheritdoc />
    public PortPrivilegeDecision Evaluate(IReadOnlyList<int>? declaredPorts, string? binaryPath)
        => new()
        {
            State = PortPrivilegeState.Unsupported,
            Reason = PortPrivilegeReason.NotLinux,
            BinaryPath = binaryPath,
            Detail = InfrastructureStrings.PrivilegeNotLinux,
        };

    /// <inheritdoc />
    public Task<PrivilegeActionResult> GrantAsync(string binaryPath, CancellationToken ct)
        => Task.FromResult(PrivilegeActionResult.Fail(InfrastructureStrings.PrivilegeNotLinux));

    /// <inheritdoc />
    public Task<PrivilegeActionResult> RevokeAsync(string binaryPath, CancellationToken ct)
        => Task.FromResult(PrivilegeActionResult.Fail(InfrastructureStrings.PrivilegeNotLinux));
}
