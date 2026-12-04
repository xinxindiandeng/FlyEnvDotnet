namespace FlyEnv.Core.Errors;

/// <summary>
/// 错误码：全局唯一、分层（{域}.{模块}.{编号}），如 "core.module.duplicate"。
/// 不可变值对象；禁止在领域层硬编码消息字符串（P9）。
/// </summary>
public readonly record struct ErrorCode
{
    /// <summary>分层错误码字符串。</summary>
    public string Code { get; }

    /// <summary>构造错误码。</summary>
    /// <param name="code">分层码；空归一为空。</param>
    public ErrorCode(string code) => Code = code ?? string.Empty;

    /// <summary>空错误码。</summary>
    public static ErrorCode None => new(string.Empty);

    /// <summary>以码字符串呈现。</summary>
    public override string ToString() => Code;
}

/// <summary>
/// 错误信封：结构化错误信息载体（开发文档 C5 / 编程规范 §13）。
/// 携带错误码、消息、追踪号、时间戳、扩展详情；供日志/审计/UI 统一消费。
/// </summary>
public sealed record ErrorEnvelope
{
    /// <summary>错误码。</summary>
    public ErrorCode Code { get; init; }

    /// <summary>人类可读消息（禁含敏感信息）。</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>追踪号（来自 OperationContext.TraceId）。</summary>
    public string? TraceId { get; init; }

    /// <summary>发生时间（UTC）。</summary>
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>扩展详情键值对（如路径/端口）。</summary>
    public IReadOnlyDictionary<string, string> Details { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// FlyEnv 异常根（开发文档 C5）。
/// 所有领域/基础设施异常的基类，携带分层错误码。
/// </summary>
public abstract class FlyEnvException : Exception
{
    /// <summary>分层错误码。</summary>
    public ErrorCode Code { get; }

    /// <summary>构造根异常。</summary>
    /// <param name="code">错误码。</param>
    /// <param name="message">消息。</param>
    protected FlyEnvException(ErrorCode code, string message) : base(message) => Code = code;

    /// <summary>构造根异常（带内部异常）。</summary>
    /// <param name="code">错误码。</param>
    /// <param name="message">消息。</param>
    /// <param name="inner">内部异常（禁止吞 OCE，FLY1006）。</param>
    protected FlyEnvException(ErrorCode code, string message, Exception inner) : base(message, inner) => Code = code;
}

/// <summary>
/// 基础设施异常：外部交互失败（进程/网络/文件/特权）转为此类，挂 ErrorEnvelope（开发文档 C5/P9）。
/// 禁止跨模块裸抛第三方异常——统一经此封装。
/// </summary>
public sealed class InfrastructureException : FlyEnvException
{
    /// <summary>结构化错误信封。</summary>
    public ErrorEnvelope Envelope { get; }

    /// <summary>由错误信封构造。</summary>
    /// <param name="envelope">错误信封。</param>
    public InfrastructureException(ErrorEnvelope envelope)
        : base(envelope.Code, envelope.Message) => Envelope = envelope;

    /// <summary>由错误信封构造（携带内部异常）。</summary>
    /// <param name="envelope">错误信封。</param>
    /// <param name="inner">内部异常（禁止吞 OCE，FLY1006）。</param>
    public InfrastructureException(ErrorEnvelope envelope, Exception inner)
        : base(envelope.Code, envelope.Message, inner) => Envelope = envelope;
}

/// <summary>
/// 领域异常：可预期业务失败（如模块未安装、版本不存在）。
/// </summary>
public sealed class DomainException : FlyEnvException
{
    /// <summary>由错误信封构造。</summary>
    /// <param name="envelope">错误信封。</param>
    public DomainException(ErrorEnvelope envelope) : base(envelope.Code, envelope.Message) { }
}

/// <summary>
/// 配置异常：配置损坏/缺失/校验失败（开发文档 C5/I10 自愈）。
/// </summary>
public sealed class ConfigurationException : FlyEnvException
{
    /// <summary>由错误信封构造。</summary>
    /// <param name="envelope">错误信封。</param>
    public ConfigurationException(ErrorEnvelope envelope) : base(envelope.Code, envelope.Message) { }
}

/// <summary>
/// 操作结果状态（开发文档 C5）。
/// </summary>
public enum OperationStatus
{
    /// <summary>成功。</summary>
    Success,

    /// <summary>失败。</summary>
    Failure,

    /// <summary>部分成功（批量场景）。</summary>
    Partial,

    /// <summary>已取消。</summary>
    Cancelled,

    /// <summary>未找到。</summary>
    NotFound,
}

/// <summary>
/// 无值操作结果（开发文档 C5 / 编程规范 §8）。
/// 领域可预期失败返回此类型，禁止用异常做业务控制流。
/// </summary>
public readonly record struct OperationResult
{
    /// <summary>状态。</summary>
    public OperationStatus Status { get; init; }

    /// <summary>失败时的错误信封。</summary>
    public ErrorEnvelope? Error { get; init; }

    /// <summary>是否成功。</summary>
    public bool Succeeded => Status == OperationStatus.Success;

    /// <summary>构造成功结果。</summary>
    /// <returns>成功结果。</returns>
    public static OperationResult Ok() => new() { Status = OperationStatus.Success };

    /// <summary>由错误信封构造失败结果。</summary>
    /// <param name="error">错误信封。</param>
    /// <returns>失败结果。</returns>
    public static OperationResult Fail(ErrorEnvelope error) => new() { Status = OperationStatus.Failure, Error = error };
}

/// <summary>
/// 带值操作结果（开发文档 C5 / 编程规范 §8）。
/// </summary>
/// <typeparam name="T">结果值类型。</typeparam>
public readonly record struct OperationResult<T>
{
    /// <summary>状态。</summary>
    public OperationStatus Status { get; init; }

    /// <summary>成功时的值。</summary>
    public T? Value { get; init; }

    /// <summary>失败时的错误信封。</summary>
    public ErrorEnvelope? Error { get; init; }

    /// <summary>是否成功。</summary>
    public bool Succeeded => Status == OperationStatus.Success;

    /// <summary>构造成功结果。</summary>
    /// <param name="value">结果值。</param>
    /// <returns>成功结果。</returns>
    public static OperationResult<T> Ok(T value) => new() { Status = OperationStatus.Success, Value = value };

    /// <summary>由错误信封构造失败结果。</summary>
    /// <param name="error">错误信封。</param>
    /// <returns>失败结果。</returns>
    public static OperationResult<T> Fail(ErrorEnvelope error) => new() { Status = OperationStatus.Failure, Error = error };
}
