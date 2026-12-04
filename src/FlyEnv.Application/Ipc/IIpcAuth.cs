using FlyEnv.Ipc.Protocol;

namespace FlyEnv.Application.Ipc;

/// <summary>
/// IPC 连接鉴权钩子（开发文档 A2 / I4 接入点）。
/// 握手阶段由路由层调用，校验对端令牌/角色合法性。
/// </summary>
public interface IIpcAuth
{
    /// <summary>校验一次握手的合法性。</summary>
    /// <param name="hello">对端握手信息（含令牌）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>true=允许连接。</returns>
    Task<bool> ValidateAsync(ProtocolHello hello, CancellationToken ct);
}

/// <summary>
/// 默认鉴权：放行所有（无隔离的开发/诊断场景）。
/// 生产环境由 I4 替换为令牌/证书校验实现。
/// </summary>
public sealed class AllowAllIpcAuth : IIpcAuth
{
    /// <inheritdoc />
    public Task<bool> ValidateAsync(ProtocolHello hello, CancellationToken ct) => Task.FromResult(true);
}

/// <summary>
/// 一次性令牌鉴权（H4 Helper 等受限场景）：校验握手令牌是否在有效集合内。
/// </summary>
public sealed class TokenIpcAuth : IIpcAuth
{
    private readonly Func<string, bool> _isValid;

    /// <summary>构造令牌鉴权器。</summary>
    /// <param name="isValid">判定令牌有效的谓词。</param>
    public TokenIpcAuth(Func<string, bool> isValid) => _isValid = isValid;

    /// <inheritdoc />
    public Task<bool> ValidateAsync(ProtocolHello hello, CancellationToken ct) => Task.FromResult(_isValid(hello.Token));
}
