using System.IO;
using System.Text;
using System.Text.Json;
using FlyEnv.Infrastructure.Ipc;
using FlyEnv.Ipc.Protocol;

namespace FlyEnv.Ipc;

/// <summary>
/// Worker 协议：在 PipeTransport 之上收发 IpcEnvelope 并序列化 Body（X1）。
/// 连接建立后由 Desktop/ModuleHost/Helper 使用；与具体传输解耦。
/// </summary>
public sealed class WorkerProtocol : IAsyncDisposable
{
    private readonly PipeTransport _transport;

    /// <summary>基于流构造协议（命名管道/UDS 连接后）。</summary>
    /// <param name="stream">双向流。</param>
    /// <returns>协议实例。</returns>
    public static WorkerProtocol OverStream(Stream stream) => new(PipeTransport.OverStream(stream));

    private WorkerProtocol(PipeTransport transport) => _transport = transport;

    /// <summary>
    /// 发送一条消息（信封 + 具体消息序列化进 Body）。
    /// </summary>
    /// <typeparam name="T">具体消息类型（须在 IpcJsonContext 注册）。</typeparam>
    /// <param name="kind">消息种类。</param>
    /// <param name="message">具体消息。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task SendAsync<T>(MessageKind kind, T message, CancellationToken ct) where T : class
    {
        var body = JsonSerializer.Serialize(message, typeof(T), IpcJsonContext.Default);
        var envelope = new IpcEnvelope { Kind = kind, Body = body };
        var json = JsonSerializer.Serialize(envelope, typeof(IpcEnvelope), IpcJsonContext.Default);
        await _transport.SendFrameAsync(Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 接收一条信封；连接关闭返回 null。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>信封或 null（关闭）。</returns>
    public async Task<IpcEnvelope?> ReceiveAsync(CancellationToken ct)
    {
        var bytes = await _transport.ReceiveFrameAsync(ct).ConfigureAwait(false);
        if (bytes is null)
            return null;
        var json = Encoding.UTF8.GetString(bytes);
        return (IpcEnvelope?)JsonSerializer.Deserialize(json, typeof(IpcEnvelope), IpcJsonContext.Default);
    }

    /// <summary>
    /// 从信封中反序列化具体消息。
    /// </summary>
    /// <typeparam name="T">具体消息类型。</typeparam>
    /// <param name="envelope">信封。</param>
    /// <returns>具体消息或 null。</returns>
    public T? ReadBody<T>(IpcEnvelope envelope) where T : class
        => (T?)JsonSerializer.Deserialize(envelope.Body, typeof(T), IpcJsonContext.Default);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _transport.DisposeAsync();

    /// <summary>
    /// 直接发送一个已构造好的信封（携带 CorrelationId/Response 等路由字段）。
    /// 用于 A2 路由层构造请求/响应帧。
    /// </summary>
    /// <param name="envelope">信封。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task SendEnvelopeAsync(IpcEnvelope envelope, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(envelope, typeof(IpcEnvelope), IpcJsonContext.Default);
        await _transport.SendFrameAsync(Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
    }
}
