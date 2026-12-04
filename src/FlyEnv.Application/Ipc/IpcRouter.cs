using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Errors;
using FlyEnv.Ipc;
using FlyEnv.Ipc.Protocol;

namespace FlyEnv.Application.Ipc;

/// <summary>
/// IPC 路由实现（A2）：客户端调用面（连接 / 请求-响应 / 单向流 / 广播）与共享基础设施。
/// 服务端监听、握手与读循环见 <c>IpcRouter.Server.cs</c>；契约见 <see cref="IIpcRouter"/>。
/// </summary>
public sealed partial class IpcRouter : IIpcRouter
{
    // 协议版本（单一事实源 ProtocolCompatibility；兼容判定同在其内，A10）。
    private const string ProtocolVersion = ProtocolCompatibility.Current;

    // 单次 CallAsync 等待响应上限（防永久挂起）。
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(30);

    private readonly string _pipeName;
    private readonly IBackgroundTaskRegistry _registry;
    private readonly IIpcAuth _auth;
    private readonly ConcurrentDictionary<string, Session> _sessions = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pending = new();
    private readonly ConcurrentDictionary<(string SessionId, MessageKind Kind), StreamSlot> _streams = new();
    private Func<MessageKind, string, CancellationToken, Task<string>>? _handler;
    private CancellationTokenSource? _serverCts;

    private sealed record Session(string Id, string Role, WorkerProtocol Protocol, CancellationTokenSource Cts);

    private sealed record StreamSlot(Channel<object> Channel, Type ElementType);

    /// <summary>构造 IPC 路由。</summary>
    /// <param name="pipeName">管道名（服务端监听名；客户端同名校连）。</param>
    /// <param name="registry">后台任务登记器（A14，用于派生读循环）。</param>
    /// <param name="auth">鉴权钩子（默认放行）。</param>
    public IpcRouter(string pipeName, IBackgroundTaskRegistry registry, IIpcAuth? auth = null)
    {
        _pipeName = pipeName;
        _registry = registry;
        _auth = auth ?? new AllowAllIpcAuth();
    }

    /// <inheritdoc />
    public Task AcceptAsync(CancellationToken ct)
        => _registry.RunTrackedAsync(c => AcceptLoopAsync(c), "ipc-accept", ct);

    /// <inheritdoc />
    public IReadOnlyCollection<string> SessionIds => _sessions.Keys.ToArray();

    /// <inheritdoc />
    public void SetRequestHandler(Func<MessageKind, string, CancellationToken, Task<string>> handler) => _handler = handler;

    /// <inheritdoc />
    public async Task<OperationResult<string>> ConnectAsync(string pipeName, ProtocolHello hello, CancellationToken ct)
    {
        try
        {
            var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(ct).ConfigureAwait(false);
            var proto = WorkerProtocol.OverStream(client);

            // 客户端先发握手。
            await SendAsync(proto, MessageKind.Hello, hello, typeof(ProtocolHello), string.Empty, response: false, ct).ConfigureAwait(false);

            // 等待服务端回执。
            var reply = await proto.ReceiveAsync(ct).ConfigureAwait(false);
            if (reply is null)
                return OperationResult<string>.Fail(Envelope(new ErrorCode("app.ipc.handshakeClosed"), ApplicationStrings.IpcHandshakeClosed));
            var serverHello = (ProtocolHello?)JsonSerializer.Deserialize(reply.Body, typeof(ProtocolHello), IpcJsonContext.Default);
            if (serverHello is null || !serverHello.Accepted)
                return OperationResult<string>.Fail(Envelope(new ErrorCode("app.ipc.handshakeRejected"), ApplicationStrings.IpcHandshakeRejected));
            if (!IsCompatible(serverHello.Version, hello.Version))
                return OperationResult<string>.Fail(Envelope(new ErrorCode("app.ipc.versionMismatch"), string.Format(CultureInfo.CurrentCulture, ApplicationStrings.IpcVersionMismatch, serverHello.Version, hello.Version)));

            var id = Guid.NewGuid().ToString("N");
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var session = new Session(id, hello.Role, proto, cts);
            _sessions[id] = session;

            // 派生读循环（登记，满足 FLY1003）。
            _ = _registry.RunTrackedAsync(c => ReadLoopAsync(session, c), "ipc-read", cts.Token);
            return OperationResult<string>.Ok(id);
        }
        catch (Exception ex)
        {
            return OperationResult<string>.Fail(Envelope(new ErrorCode("app.ipc.connectFailed"), string.Format(CultureInfo.CurrentCulture, ApplicationStrings.IpcConnectFailed, ex.Message)));
        }
    }

    /// <inheritdoc />
    public async Task<OperationResult<TResponse>> CallAsync<TRequest, TResponse>(string sessionId, MessageKind kind, TRequest request, CancellationToken ct)
        where TRequest : class where TResponse : class
    {
        if (!_sessions.TryGetValue(sessionId, out var session))
            return OperationResult<TResponse>.Fail(Envelope(new ErrorCode("app.ipc.noSession"), string.Format(CultureInfo.CurrentCulture, ApplicationStrings.IpcNoSession, sessionId)));

        var corr = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[corr] = tcs;
        try
        {
            await SendAsync(session.Protocol, kind, request, typeof(TRequest), corr, response: false, ct).ConfigureAwait(false);
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(CallTimeout, ct)).ConfigureAwait(false);
            if (completed != tcs.Task)
                return OperationResult<TResponse>.Fail(Envelope(new ErrorCode("app.ipc.callTimeout"), ApplicationStrings.IpcCallTimeout));
            var body = await tcs.Task.ConfigureAwait(false);
            var resp = (TResponse?)JsonSerializer.Deserialize(body, typeof(TResponse), IpcJsonContext.Default);
            return OperationResult<TResponse>.Ok(resp!);
        }
        catch (Exception ex)
        {
            return OperationResult<TResponse>.Fail(Envelope(new ErrorCode("app.ipc.callFailed"), string.Format(CultureInfo.CurrentCulture, ApplicationStrings.IpcCallFailed, ex.Message)));
        }
        finally
        {
            _pending.TryRemove(corr, out _);
        }
    }

    /// <inheritdoc />
    public IAsyncEnumerable<T> StreamAsync<T>(string sessionId, MessageKind kind, CancellationToken ct) where T : class
    {
        var channel = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        _streams[(sessionId, kind)] = new StreamSlot(channel, typeof(T));

        async IAsyncEnumerable<T> Produce([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken inner = default)
        {
            try
            {
                await foreach (var item in channel.Reader.ReadAllAsync(inner).ConfigureAwait(false))
                    yield return (T)item;
            }
            finally
            {
                _streams.TryRemove((sessionId, kind), out _);
                channel.Writer.TryComplete();
            }
        }

        return Produce();
    }

    /// <inheritdoc />
    public async Task BroadcastAsync<T>(MessageKind kind, T message, CancellationToken ct) where T : class
    {
        foreach (var session in _sessions.Values)
            await SendAsync(session.Protocol, kind, message, typeof(T), string.Empty, response: false, ct).ConfigureAwait(false);
    }

    // 会话移除：取消 + 释放令牌源，异步释放协议（不阻塞调用线程）。
    private void RemoveSession(string id)
    {
        if (_sessions.TryRemove(id, out var session))
        {
            try { session.Cts.Cancel(); } catch (Exception) { /* 忽略重复取消 */ }
            try { session.Cts.Dispose(); } catch (Exception) { /* 忽略 */ }
            _ = session.Protocol.DisposeAsync();
        }
    }

    private static async Task SendAsync(WorkerProtocol proto, MessageKind kind, object message, Type type, string corr, bool response, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(message, type, IpcJsonContext.Default);
        await proto.SendEnvelopeAsync(new IpcEnvelope { Kind = kind, Body = body, CorrelationId = corr, Response = response }, ct).ConfigureAwait(false);
    }

    // 版本兼容：主版本相等且服务端次版本 ≥ 客户端（向后兼容，A2/A10 统一语义）。
    private static bool IsCompatible(string server, string client) => ProtocolCompatibility.IsCompatible(server, client);

    private static ErrorEnvelope Envelope(ErrorCode code, string message) => new() { Code = code, Message = message };

    /// <inheritdoc />
    /// <remarks>
    /// 同步完成（不 await）：仅供关停期调用。曾用裸 <c>await Task.Yield()</c> 收尾，
    /// 在"UI 消息泵已退出、主线程同步等待关停"的场景会捕获已停止的 Dispatcher 同步上下文而死锁。
    /// 本方法无真正的异步工作，故直接返回已完成的 ValueTask。
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        if (_serverCts is not null)
        {
            try { _serverCts.Cancel(); } catch (Exception) { /* 忽略 */ }
            try { _serverCts.Dispose(); } catch (Exception) { /* 忽略 */ }
        }

        foreach (var id in _sessions.Keys.ToArray())
            RemoveSession(id);

        foreach (var slot in _streams.Values)
            slot.Channel.Writer.TryComplete();

        return ValueTask.CompletedTask;
    }
}
