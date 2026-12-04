using System.IO.Pipes;
using System.Text.Json;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Ipc;
using FlyEnv.Ipc.Protocol;
using FlyEnv.Modules.Generated;

namespace FlyEnv.Hosts.ModuleHost;

/// <summary>
/// ModuleHost Worker 客户端（开发文档 H3 / X1）。
/// 作为独立进程被 Desktop（H1）经 <c>flyenv-mh --engine --manifest</c> 拉起：
/// 连接 Desktop 管道 → 握手（一次性令牌）→ 能力通告 → 心跳 + 读循环（处理 drain）。
/// 全程仅用 await + PeriodicTimer，禁裸 Task.Run（P10 / FLY1002）。
/// P0 边界：不执行任何服务（A3 留待 P3）；收到 ExecRequest 回 ExecError。
/// </summary>
public sealed class ModuleHostClient
{
    private readonly string _pipeName;
    private readonly string _engine;
    private readonly string _manifestPath;
    private readonly string _token;

    /// <summary>构造 ModuleHost 客户端。</summary>
    /// <param name="pipeName">Desktop 监听的管道名。</param>
    /// <param name="engine">引擎种类（aot/jit/script/declarative）。</param>
    /// <param name="manifestPath">声明式 manifest 路径（可空）。</param>
    /// <param name="token">一次性握手令牌（由 Desktop 注入）。</param>
    public ModuleHostClient(string pipeName, string engine, string manifestPath, string token)
    {
        _pipeName = pipeName;
        _engine = engine;
        _manifestPath = manifestPath;
        _token = token;
    }

    /// <summary>
    /// 运行客户端生命周期：握手 → 能力通告 → 心跳/读循环，直到 drain 或取消。
    /// </summary>
    /// <param name="ct">取消令牌（关停/信号）。</param>
    public async Task RunAsync(CancellationToken ct)
    {
        using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(ct).ConfigureAwait(false);
        await using var proto = WorkerProtocol.OverStream(client);

        // 握手：客户端先发 Hello（携带一次性令牌）。
        var hello = new ProtocolHello { Version = ProtocolCompatibility.Current, Role = "modulehost", Token = _token };
        await proto.SendAsync(MessageKind.Hello, hello, ct).ConfigureAwait(false);
        var reply = await proto.ReceiveAsync(ct).ConfigureAwait(false);
        if (reply is null)
            throw new InvalidOperationException(ModuleHostStrings.HandshakeClosed);
        var serverHello = proto.ReadBody<ProtocolHello>(reply);
        if (serverHello is null || !serverHello.Accepted)
            throw new InvalidOperationException(ModuleHostStrings.HandshakeRejected);

        // 能力通告：声明本宿主可服务的模块（X7 编译期注册 + 声明式 manifest）。
        var modules = CollectModules();
        await proto.SendAsync(MessageKind.Capability, new CapabilityAdvertise
        {
            Capabilities = new[] { _engine },
            Platform = DetectPlatform(),
        }, ct).ConfigureAwait(false);
        await proto.SendAsync(MessageKind.InitSnapshot, new InitSnapshot
        {
            ModuleFlags = modules,
            Version = ProtocolCompatibility.Current,
        }, ct).ConfigureAwait(false);

        // 心跳 + 读循环并发；任一结束即优雅退出。
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeat = HeartbeatLoopAsync(proto, linked.Token);
        var reader = ReadLoopAsync(proto, linked.Token);
        await Task.WhenAny(heartbeat, reader).ConfigureAwait(false);
        linked.Cancel();
        try { await Task.WhenAll(heartbeat, reader).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* 正常关停 */ }
    }

    // 周期心跳：默认 5s 一跳；取消即退出（P10 结构化并发）。
    private async Task HeartbeatLoopAsync(WorkerProtocol proto, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            await proto.SendAsync(MessageKind.Heartbeat, new Heartbeat
            {
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            }, ct).ConfigureAwait(false);
        }
    }

    // 读循环：处理服务端下发的 Control（drain）与 ExecRequest（P0 拒绝执行）。
    private async Task ReadLoopAsync(WorkerProtocol proto, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var env = await proto.ReceiveAsync(ct).ConfigureAwait(false);
            if (env is null)
                return; // 连接关闭 → 退出
            if (env.Kind == MessageKind.Control)
            {
                var cmd = proto.ReadBody<ControlCommand>(env);
                if (cmd?.Command == "drain")
                    return; // 优雅回收
            }
            else if (env.Kind == MessageKind.ExecRequest)
            {
                var req = proto.ReadBody<ExecRequest>(env);
                await proto.SendAsync(MessageKind.ExecError, new ExecError
                {
                    RequestId = req?.RequestId ?? string.Empty,
                    Message = ModuleHostStrings.ExecNotSupported,
                }, ct).ConfigureAwait(false);
            }
        }
    }

    // 收集可注册模块：X7 编译期注册表 + 声明式 manifest（若存在）。
    private IReadOnlyList<string> CollectModules()
    {
        var list = new List<string>();
        foreach (var d in ModuleCatalogGenerated.GeneratedModules())
            list.Add(d.Flag.Name);
        if (File.Exists(_manifestPath))
        {
            try
            {
                var doc = JsonDocument.Parse(File.ReadAllText(_manifestPath));
                if (doc.RootElement.TryGetProperty("modules", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String)
                            list.Add(item.GetString()!);
                }
            }
            catch (JsonException) { /* manifest 损坏：忽略，仅用编译期模块 */ }
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static PlatformId DetectPlatform()
    {
        if (OperatingSystem.IsWindows()) return PlatformId.Windows;
        if (OperatingSystem.IsLinux()) return PlatformId.Linux;
        if (OperatingSystem.IsMacOS()) return PlatformId.MacOS;
        return PlatformId.Other;
    }
}
