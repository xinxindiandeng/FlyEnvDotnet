using System.Globalization;
using System.Text;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Sites;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Infrastructure.Sites;

// 跨进程并发夹具：只做三件事，供 FlyEnv.NonFunctional.Tests 验证「本地多实例/多用户并发」。
// 为什么必须是独立进程：进程内锁（SemaphoreSlim）证明不了跨进程互斥；只有真正拉起多个
// OS 进程共享同一 runpath / 锁文件，才能暴露「最后写入者赢」这类只在多实例下出现的缺陷。
// 约定：成功退出码 0；失败退出码 1 并把原因写到 stderr（测试侧据此定位）。

if (args.Length == 0)
    return Fail("用法：lock <锁名> <持锁毫秒> <事件日志> | runtime <运行根> <flag> <迭代次数> | site <站点库> <前缀> <数量>");

try
{
    return args[0] switch
    {
        "lock" => await RunLockAsync(args).ConfigureAwait(false),
        "runtime" => await RunRuntimeAsync(args).ConfigureAwait(false),
        "site" => await RunSiteAsync(args).ConfigureAwait(false),
        _ => Fail($"未知模式：{args[0]}"),
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

// 模式 lock：拿 GlobalFileLock → 记录 ENTER → 持锁 → 记录 EXIT → 释放。
// 事件时间戳用 DateTime.UtcNow.Ticks：同一台机器上多进程共享同一个系统时钟，
// 测试按时间排序后检查 ENTER/EXIT 是否严格交替（无重叠 = 跨进程互斥成立）。
static async Task<int> RunLockAsync(string[] args)
{
    if (args.Length < 4 || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var holdMs))
        return Fail("用法：lock <锁名> <持锁毫秒> <事件日志>");

    var name = args[1];
    var logPath = args[3];
    var fileLock = new GlobalFileLock();

    using var lease = await fileLock.AcquireAsync(name, CancellationToken.None).ConfigureAwait(false);
    var pid = Environment.ProcessId;
    AppendLine(logPath, "ENTER " + pid.ToString(CultureInfo.InvariantCulture) + " " + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
    await Task.Delay(holdMs).ConfigureAwait(false);
    AppendLine(logPath, "EXIT " + pid.ToString(CultureInfo.InvariantCulture) + " " + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
    return 0;
}

// 模式 runtime：反复保存自己的运行态并读取全部运行态。
// 任何一次读到空版本 / 非正 PID / 空 flag 都视为并发损坏（原子替换被破坏），返回 1。
static async Task<int> RunRuntimeAsync(string[] args)
{
    if (args.Length < 4 || !int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var iterations))
        return Fail("用法：runtime <运行根> <flag> <迭代次数>");

    var runPath = args[1];
    var flag = new ModuleFlag(args[2]);
    var store = new RuntimeStore(new PathConfiguration(runPath));
    var ct = CancellationToken.None;

    for (var i = 0; i < iterations; i++)
    {
        var version = "1.0." + i.ToString(CultureInfo.InvariantCulture);
        await store.SaveAsync(new ServiceRuntimeEntry
        {
            Flag = flag,
            Version = version,
            Pid = Environment.ProcessId,
            State = ServiceRunState.Running,
            StartedAt = DateTimeOffset.UtcNow,
            InstallPath = Path.Combine(runPath, "modules", flag.Name, version),
            Ports = new[] { 8000 + i },
        }, ct).ConfigureAwait(false);

        var all = await store.LoadAllAsync(ct).ConfigureAwait(false);
        foreach (var entry in all)
        {
            if (string.IsNullOrWhiteSpace(entry.Version) || entry.Pid <= 0 || string.IsNullOrEmpty(entry.Flag.Name))
                return Fail($"读到不完整运行态：flag={entry.Flag.Name} version={entry.Version} pid={entry.Pid}");
        }
    }

    return 0;
}

// 模式 site：向同一份站点库写入本进程独有的站点。
// 多个进程同时做「读-改-写」时，没有跨进程互斥就会丢更新——测试在主进程核对总数。
static async Task<int> RunSiteAsync(string[] args)
{
    if (args.Length < 4 || !int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
        return Fail("用法：site <站点库路径> <名称前缀> <站点数>");

    var storePath = args[1];
    var prefix = args[2];
    var store = new SiteStore(storePath);
    var parent = Path.GetDirectoryName(Path.GetFullPath(storePath)) ?? ".";

    for (var i = 0; i < count; i++)
    {
        var name = prefix + "-" + i.ToString(CultureInfo.InvariantCulture) + ".test";
        await store.SaveAsync(new SiteSpec
        {
            Name = name,
            Root = Path.Combine(parent, "www", name),
        }, CancellationToken.None).ConfigureAwait(false);
    }

    return 0;
}

// 多进程并发追加同一行日志：FileShare.ReadWrite 允许别的进程同时读写，
// Windows 上仍可能撞到短暂的共享冲突，所以带有限重试（夹具本身不是被测对象）。
static void AppendLine(string path, string line)
{
    var bytes = Encoding.UTF8.GetBytes(line + "\n");
    for (var attempt = 0; ; attempt++)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
            return;
        }
        catch (IOException) when (attempt < 50)
        {
            Thread.Sleep(10);
        }
    }
}
