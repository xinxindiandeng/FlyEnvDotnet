using System.IO.Pipes;
using System.Text.Json;
using FlyEnv.Ipc;
using FlyEnv.Ipc.Protocol;

namespace FlyEnv.Application.Ipc;

/// <summary>
/// IPC 路由服务端面：监听 → 握手 → 会话登记 → 读循环 → 信封分发。
/// 客户端调用面见 <c>IpcRouter.cs</c>；契约见 <see cref="IIpcRouter"/>。
/// </summary>
public sealed partial class IpcRouter
{
    // 服务端监听循环：接受连接 → 握手 → 登记 → 派生读循环。
    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        _serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (!_serverCts.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 254, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(_serverCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (server is not null)
                    await server.DisposeAsync().ConfigureAwait(false);
                break;
            }
            catch (Exception)
            {
                if (server is not null)
                    await server.DisposeAsync().ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromMilliseconds(200), _serverCts.Token).ConfigureAwait(false);
                continue;
            }

            // 派生连接处理（登记后台任务；_ = 抑制 CS4014，任务由 registry 持有）。
            _ = _registry.RunTrackedAsync(c => HandleConnectionAsync(server, c), "ipc-conn", _serverCts.Token);
        }
    }

    // 单连接处理：握手 → 读循环（同任务内）。
    private async Task HandleConnectionAsync(NamedPipeServerStream stream, CancellationToken ct)
    {
        WorkerProtocol? proto = null;
        try
        {
            proto = WorkerProtocol.OverStream(stream);
            var hello = await proto.ReceiveAsync(ct).ConfigureAwait(false);
            if (hello is null)
                return;
            var clientHello = (ProtocolHello?)JsonSerializer.Deserialize(hello.Body, typeof(ProtocolHello), IpcJsonContext.Default);
            if (clientHello is null)
                return;

            var accepted = await _auth.ValidateAsync(clientHello, ct).ConfigureAwait(false);
            var reply = clientHello with { Accepted = accepted, Version = ProtocolVersion };
            await proto.SendEnvelopeAsync(new IpcEnvelope { Kind = MessageKind.Hello, Body = JsonSerializer.Serialize(reply, typeof(ProtocolHello), IpcJsonContext.Default) }, ct).ConfigureAwait(false);
            if (!accepted)
                return;

            var id = Guid.NewGuid().ToString("N");
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var session = new Session(id, clientHello.Role, proto, cts);
            _sessions[id] = session;

            // 读循环：在同任务内执行（握手后进入）。
            await ReadLoopAsync(session, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常关停。
        }
        catch (Exception)
        {
            // 异常连接：忽略并清理。
        }
        finally
        {
            if (proto is not null)
                await proto.DisposeAsync().ConfigureAwait(false);
        }
    }

    // 读循环：分发信封（响应配对 / 入站调用 / 单向流）。
    private async Task ReadLoopAsync(Session session, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var env = await session.Protocol.ReceiveAsync(ct).ConfigureAwait(false);
                if (env is null)
                    break;
                await DispatchAsync(session, env, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关停。
        }
        catch (Exception)
        {
            // 连接异常：清理。
        }
        finally
        {
            RemoveSession(session.Id);
        }
    }

    private async Task DispatchAsync(Session session, IpcEnvelope env, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(env.CorrelationId))
        {
            if (env.Response)
            {
                if (_pending.TryRemove(env.CorrelationId, out var tcs))
                    tcs.TrySetResult(env.Body);
            }
            else
            {
                // 入站调用：经处理器应答（缺处理器回空对象，调用方自行解释）。
                var respBody = _handler is null ? "{}" : await _handler(env.Kind, env.Body, ct).ConfigureAwait(false);
                var respEnv = new IpcEnvelope { Kind = env.Kind, Body = respBody, CorrelationId = env.CorrelationId, Response = true };
                await session.Protocol.SendEnvelopeAsync(respEnv, ct).ConfigureAwait(false);
            }
        }
        else if (_streams.TryGetValue((session.Id, env.Kind), out var slot))
        {
            var obj = JsonSerializer.Deserialize(env.Body, slot.ElementType, IpcJsonContext.Default);
            if (obj is not null)
                await slot.Channel.Writer.WriteAsync(obj, ct).ConfigureAwait(false);
        }
    }
}
