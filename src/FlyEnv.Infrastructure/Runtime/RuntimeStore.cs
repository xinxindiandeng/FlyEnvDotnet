using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Security;

namespace FlyEnv.Infrastructure.Runtime;

/// <summary>
/// 运行态存储实现（A11 / P3 第 4 步）。
/// 持久化 ServiceRuntimeEntry 到 &lt;runpath&gt;/runtime/&lt;flag&gt;.json。
/// 启动成功写文件，停止成功删文件，启动对账扫描全部文件。
/// 决策：每服务一个 JSON 文件（简单、原子、易诊断）；AOT 友好（System.Text.Json 源生成）。
/// ponytail: 多实例并发写同一 flag 由 Coordinator 单飞保证（此处不加文件锁）。
/// </summary>
public sealed class RuntimeStore : IRuntimeStore
{
    private readonly string _runtimeDir;
    // AOT 友好序列化选项（不用源生成上下文，因 ServiceRuntimeEntry 含 ModuleFlag 值对象，
    // 默认 JSON 序列化已足够且 AOT 兼容；保持简单）。
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// 构造运行态存储。
    /// </summary>
    /// <param name="paths">路径配置（取 RuntimeDir）。</param>
    public RuntimeStore(IPathConfiguration paths)
    {
        _runtimeDir = paths.RuntimeDir;
    }

    // 替换旧文件的重试预算（按时间而不是次数）。
    // 为什么不是"6 次 × 递增退避"：Windows 上 Move 被拒有两种常态——目标文件正被另一方读，
    // 或刚写出的临时文件正被杀软扫描。次数式总窗口只有 ≈600ms，实测 CI 上会被连续的读句柄
    // 窗口全部撞满，于是"并发读"退化成"保存失败"（RuntimeStoreTests 边写边读用例就红在这里）。
    // 按时间给预算：读侧一让开就立刻成功，最坏也只是多等这么久。
    private static readonly TimeSpan ReplaceBudget = TimeSpan.FromSeconds(3);

    // 退避基数（每次重试线性加大，封顶 200ms：持续占用的读侧不该让保存退成"等 1 秒再试"）。
    private static readonly TimeSpan ReplaceBackoff = TimeSpan.FromMilliseconds(40);

    /// <inheritdoc />
    public async Task SaveAsync(ServiceRuntimeEntry entry, CancellationToken ct)
    {
        // 决策：目录由 PathConfiguration.Ensure 惰性创建，此处不重复。
        var path = GetFilePath(entry.Flag);
        var json = JsonSerializer.Serialize(entry, JsonOptions);
        // 0600：运行态文件含安装绝对路径，且它是"服务是否在跑"的事实源——
        // 同机可写会让人能伪造运行态，同机可读会泄露目录结构。两者都不必付出代价。
        //
        // 原子写（.tmp + rename）而不是直接截断覆盖：截断写时若进程崩在写一半，
        // 主文件会变成半截 JSON，LoadAllAsync 只能当"损坏"跳过 → 重启后这条运行态
        // 凭空消失（进程还在跑，产品却当成没启动，用户再点启动就是第二个实例）。
        // 临时文件名必须唯一：GUI 与 CLI 是两个进程，可能同时保存同一个 flag；
        // 固定名 .tmp 会让两个写者互相截断、抢着改名（一个改走另一个的 Move 抛 FileNotFound，
        // 另一个还可能把前者的内容当成自己的写进去）。唯一名保证各写各的，最后 Move 原子替换。
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await SecureFile.WriteAllTextAsync(tempPath, json, ct).ConfigureAwait(false);
        var started = Environment.TickCount64;
        var moved = false;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, overwrite: true);
                    moved = true;
                    // 旧版本留下的固定名临时文件（升级前写崩留下的半截文件）：顺手清掉，
                    // 否则它会一直躺在 runtime 目录里。只删这一个已知名，不扫目录。
                    TryDeleteTemp(path + ".tmp");
                    return;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
                                           && Environment.TickCount64 - started < ReplaceBudget.TotalMilliseconds)
                {
                    // 另一进程（GUI 与 CLI 并存）正在读这个文件：退避后重试，别让一次读把保存打红。
                    await Task.Delay(
                        Math.Min(ReplaceBackoff.Milliseconds * attempt, 200), ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // 预算耗尽/取消时清掉自己的临时文件，别让失败路径留下垃圾。
            if (!moved)
                TryDeleteTemp(tempPath);
        }
    }

    private static void TryDeleteTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
        catch (IOException)
        {
            // 另一个进程正拿着它（或它已被别人清掉）：残留无害，LoadAllAsync 只认 *.json。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    /// <inheritdoc />
    public Task RemoveAsync(ModuleFlag flag, CancellationToken ct)
    {
        var path = GetFilePath(flag);
        // 文件不存在视为已清理（幂等，停止幂等性）。
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ServiceRuntimeEntry>> LoadAllAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_runtimeDir))
            return Array.Empty<ServiceRuntimeEntry>();

        var results = new List<ServiceRuntimeEntry>();
        // 扫描 runtime 目录下所有 .json 文件（每文件一个服务运行态）。
        foreach (var file in Directory.EnumerateFiles(_runtimeDir, "*.json"))
        {
            // Windows 的 FindFirstFile 通配是老式语义：`*.json` 也会命中 `x.json.tmp`
            // （8.3 短名兼容）。原子写的临时文件必须在这里挡掉，否则同一条运行态会被读两次。
            if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                // 共享读（允许写/删）：原子替换期间别的进程改名不该被读句柄挡在门外，
                // 读句柄也不该让 SaveAsync 的 rename 失败。
                await using var fs = new FileStream(
                    file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096,
                    FileOptions.Asynchronous);
                var entry = await JsonSerializer.DeserializeAsync<ServiceRuntimeEntry>(fs, JsonOptions, ct)
                    .ConfigureAwait(false);
                if (entry is not null)
                    results.Add(entry);
            }
            catch (JsonException)
            {
                // 损坏的 PID 文件：跳过（协调器对账不会恢复它，文件残留由下次对账或用户清理）。
                // 决策：不主动删除损坏文件（避免误删非运行态文件），仅跳过。
            }
            catch (IOException)
            {
                // IO 异常（文件被锁等）：跳过，下次对账重试。
            }
        }
        return results;
    }

    // PID 文件路径：<runtimeDir>/<flag>.json（flag 名已小写归一，文件名安全）。
    private string GetFilePath(ModuleFlag flag) => Path.Combine(_runtimeDir, flag.Name + ".json");
}
