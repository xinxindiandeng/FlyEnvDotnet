using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using Serilog;

namespace FlyEnv.Application.Packages.Sweep;

/// <summary>
/// 目标构建：把"模块名列表"变成"可遍历的目标列表"（查版本 + 探体积 + 分档）。
/// </summary>
/// <remarks>
/// <para><b>为什么选版本要用源返回顺序的第一个</b>：OneEnv 聚合接口按版本倒序返回
/// （实测 nginx 返回 1.28.0 → 1.27.4）。用字符串排序会得到 1.9.0 &gt; 1.28.0 这种错误结论；
/// 引入完整 semver 解析又超出本轮需要。源顺序即"官方推荐的最新"，直接取第一个最省事也最准。</para>
///
/// <para><b>为什么查不到版本也要生成目标</b>：模块在当前平台没有包（只发布给别的平台、
/// 或名字在源里不存在）本身就是一条需要被报告出来的事实——
/// 静默跳过会让"商店列了 73 个服务但只测了 40 个"变得无从察觉。</para>
/// </remarks>
public static class SweepTargetBuilder
{
    /// <summary>构建遍历目标。</summary>
    /// <param name="modules">模块标识列表。</param>
    /// <param name="manager">包管理器（查版本）。</param>
    /// <param name="platform">当前平台。</param>
    /// <param name="sizeProbe">体积探针（可为 null：不探体积，全部按"小"处理）。</param>
    /// <param name="options">遍历参数（取大服务阈值）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="isService">判定模块是否为常驻服务（null=全部按服务处理）。</param>
    /// <returns>目标列表（顺序与输入一致）。</returns>
    public static async Task<IReadOnlyList<SweepTarget>> BuildAsync(
        IEnumerable<string> modules,
        PackageManager manager,
        IPlatformInfo platform,
        IPackageSizeProbe? sizeProbe,
        SweepOptions options,
        ILogger logger,
        CancellationToken ct,
        Func<string, bool>? isService = null)
    {
        ArgumentNullException.ThrowIfNull(modules);

        var targets = new List<SweepTarget>();
        foreach (var module in modules)
        {
            ct.ThrowIfCancellationRequested();
            var flag = new ModuleFlag(module);

            IReadOnlyList<OnlineVersionItem> versions;
            try
            {
                versions = await manager.FetchVersionsAsync(flag, platform, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "遍历：查询 {Flag} 在线版本失败", flag.Name);
                targets.Add(new SweepTarget { Flag = flag.Name, IsService = isService?.Invoke(flag.Name) ?? true });
                continue;
            }

            if (versions.Count == 0)
            {
                logger.Information("遍历：{Flag} 在当前平台无可用版本", flag.Name);
                targets.Add(new SweepTarget { Flag = flag.Name, IsService = isService?.Invoke(flag.Name) ?? true });
                continue;
            }

            var item = versions[0];
            long? bytes = null;
            if (sizeProbe is not null)
                bytes = await sizeProbe.ProbeAsync(item.Url, ct).ConfigureAwait(false);

            var target = new SweepTarget
            {
                Flag = flag.Name,
                Version = item.Version,
                Url = item.Url,
                Bytes = bytes,
                Item = item,
                IsService = isService?.Invoke(flag.Name) ?? true,
            };
            targets.Add(target with { Size = SweepPlanner.Classify(target, options.LargeThresholdBytes) });
        }

        return targets;
    }
}
