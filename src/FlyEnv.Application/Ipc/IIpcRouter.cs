using FlyEnv.Core.Errors;
using FlyEnv.Ipc.Protocol;

namespace FlyEnv.Application.Ipc;

/// <summary>
/// IPC 路由契约（开发文档 A2）。
/// 在 WorkerProtocol（I9/X1）之上提供连接管理、版本协商、请求/响应、流与广播：
/// AcceptAsync（服务端监听）/ CallAsync（请求-响应）/ StreamAsync（单向流）/ BroadcastAsync（广播）。
/// 决策：服务端为每连接派生读循环（经 IBackgroundTaskRegistry 登记，满足 FLY1003）；
/// 请求-响应以 CorrelationId 配对；单向消息（心跳/事件/日志）按 (会话,种类) 路由到通道。
/// </summary>
public interface IIpcRouter : IAsyncDisposable
{
    /// <summary>服务端：开始监听并接受连接（握手后登记会话）。持续到 ct 取消。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>监听任务（可被宿主 await 以阻塞至关停）。</returns>
    Task AcceptAsync(CancellationToken ct);

    /// <summary>客户端：连接到服务端并完成握手（版本协商 + 鉴权）。</summary>
    /// <param name="pipeName">管道名。</param>
    /// <param name="hello">握手信息（角色/令牌）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>成功返回会话标识，失败返回错误。</returns>
    Task<OperationResult<string>> ConnectAsync(string pipeName, ProtocolHello hello, CancellationToken ct);

    /// <summary>请求-响应：向指定会话发送消息并等待配对响应。</summary>
    /// <typeparam name="TRequest">请求类型（须在 IpcJsonContext 注册）。</typeparam>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="sessionId">会话标识。</param>
    /// <param name="kind">消息种类。</param>
    /// <param name="request">请求消息。</param>
    /// <param name="ct">取消令牌。</param>
    Task<OperationResult<TResponse>> CallAsync<TRequest, TResponse>(string sessionId, MessageKind kind, TRequest request, CancellationToken ct)
        where TRequest : class where TResponse : class;

    /// <summary>订阅指定会话的单向流（心跳/事件/日志等）。</summary>
    /// <typeparam name="T">流消息类型。</typeparam>
    /// <param name="sessionId">会话标识。</param>
    /// <param name="kind">消息种类。</param>
    /// <param name="ct">取消令牌。</param>
    IAsyncEnumerable<T> StreamAsync<T>(string sessionId, MessageKind kind, CancellationToken ct) where T : class;

    /// <summary>向所有已连接会话广播一条单向消息。</summary>
    /// <typeparam name="T">消息类型。</typeparam>
    /// <param name="kind">消息种类。</param>
    /// <param name="message">消息。</param>
    /// <param name="ct">取消令牌。</param>
    Task BroadcastAsync<T>(MessageKind kind, T message, CancellationToken ct) where T : class;

    /// <summary>当前活动会话标识列表。</summary>
    IReadOnlyCollection<string> SessionIds { get; }

    /// <summary>设置服务端请求处理器（响应 CallAsync 的入站请求）。</summary>
    /// <param name="handler">处理器：输入 (种类, 请求体 JSON)，输出响应体 JSON。</param>
    void SetRequestHandler(Func<MessageKind, string, CancellationToken, Task<string>> handler);
}
