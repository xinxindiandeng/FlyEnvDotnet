// 心跳夹具：一个"活着就能被观测到"的最小常驻进程。
//
// 存在理由（为什么不能用 EchoFixture 顶替）：暂停/恢复要证明的是**操作系统层面的调度事实**——
// 进程还在（PID 不变），但不再获得 CPU。这种事实没法靠"查进程是否存在"证明
// （挂起和运行的进程都存在），必须找一个**只有被调度才会发生的副作用**来观测：
//   ① 每 50ms 往心跳文件追加一行 → 挂起时文件不再增长，恢复后继续增长；
//   ② 可选监听 TCP 端口 → 挂起时连接不再被 accept（端口仍被占着，所以连得上但没响应）。
//
// 用法：
//   FlyEnv.HeartbeatFixture --file <path> [--listen <port>] [--env-dump <path>]
//
// 约定（测试侧依赖，改动即破坏契约）：
//   ① 每行写入后立即落盘（不攒缓冲），否则"文件没长"会被误判成"进程被挂起"；
//   ② --listen 时对每个连接回 "HB_OK" 后关闭（一行一连接，不做长连接）；
//   ③ --env-dump 把收到的环境变量落盘（PATH 前两段 + HB_MARKER），
//      用于证明"环境注入真的进了子进程"而"没有污染宿主"；
//   ④ 永不主动退出——生命周期由测试方用树杀结束。
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

var heartbeatFile = (string?)null;
var envDumpFile = (string?)null;
var listenPort = 0;

for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--file")
        heartbeatFile = args[i + 1];
    else if (args[i] == "--env-dump")
        envDumpFile = args[i + 1];
    else if (args[i] == "--listen" && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
        listenPort = port;
}

// 环境快照：启动即写一次，测试据此断言"注入生效但未污染宿主"。
if (envDumpFile is not null)
{
    var dumpPath = Path.GetFullPath(envDumpFile);
    Directory.CreateDirectory(Path.GetDirectoryName(dumpPath)!);
    var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
    var head = string.Join('|', path.Split(Path.PathSeparator).Take(2));
    File.WriteAllText(dumpPath,
        "HB_MARKER=" + (Environment.GetEnvironmentVariable("HB_MARKER") ?? "<null>") + "\n" +
        "PATH_HEAD=" + head + "\n");
}

// 心跳线程：独立于监听循环，保证「只给 --file」时也能工作。
if (heartbeatFile is not null)
{
    var path = Path.GetFullPath(heartbeatFile);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var thread = new Thread(() =>
    {
        while (true)
        {
            // 追加一行时间戳（ticks）。用 AppendAllText 而不是持有 FileStream：
            // 每次打开-写入-关闭，确保数据真的到了磁盘，观测方读到的就是最新的。
            try { File.AppendAllText(path, DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + "\n"); }
            catch (IOException) { /* 观测方可能在读：忽略单次写失败，下一轮继续 */ }
            Thread.Sleep(50);
        }
    })
    { IsBackground = true, Name = "heartbeat" };
    thread.Start();
}

// 监听循环（可选）：证明"端口被占着且有人在服务"。
if (listenPort > 0)
{
    var listener = new TcpListener(IPAddress.Loopback, listenPort);
    listener.Start();
    while (true)
    {
        using var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
        try
        {
            using var stream = client.GetStream();
            var payload = Encoding.UTF8.GetBytes("HB_OK\n");
            await stream.WriteAsync(payload).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
        catch (IOException) { /* 客户端提前断开：忽略 */ }
    }
}

// 无监听时靠心跳线程 + 永不返回保持常驻（Main 不能退出，否则进程就死了）。
await Task.Delay(Timeout.Infinite).ConfigureAwait(false);
return 0;
