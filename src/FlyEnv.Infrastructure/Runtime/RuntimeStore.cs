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

    /// <inheritdoc />
    public async Task SaveAsync(ServiceRuntimeEntry entry, CancellationToken ct)
    {
        // 决策：目录由 PathConfiguration.Ensure 惰性创建，此处不重复。
        var path = GetFilePath(entry.Flag);
        var json = JsonSerializer.Serialize(entry, JsonOptions);
        // 0600：运行态文件含安装绝对路径，且它是"服务是否在跑"的事实源——
        // 同机可写会让人能伪造运行态，同机可读会泄露目录结构。两者都不必付出代价。
        await SecureFile.WriteAllTextAsync(path, json, ct).ConfigureAwait(false);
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
            try
            {
                var json = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
                var entry = JsonSerializer.Deserialize<ServiceRuntimeEntry>(json, JsonOptions);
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
