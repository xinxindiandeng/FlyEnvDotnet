using System.Diagnostics;
using FlyEnv.Core.PackageContracts;
using Serilog;

namespace FlyEnv.Application.Packages.Sweep;

/// <summary>
/// 商店全量遍历调度器：分批 + 流水线预取 + 磁盘守卫。
///
/// <para><b>为什么要"测一个、期间下载下一个"</b>：单个服务的耗时几乎全在两处——
/// 下载（几百 MB 的包在 runner 上要几十秒）和"启动后观察窗口"（必须等它稳定）。
/// 这两段互不依赖：完全可以一边等 A 稳定、一边把 B 拉下来。
/// 串行做法（下载 A → 测 A → 下载 B → 测 B）会把下载时间整体串进总时长；
/// 流水线做法把它藏进测试时间里，总时长从 Σ(下载+测试) 降到 max(Σ下载, Σ测试) 量级。</para>
///
/// <para><b>为什么预取只下载不安装</b>：见 <see cref="PackageManager.PrefetchAsync"/> 注释——
/// 包索引是"读全量→改→写全量"且没有锁，两个安装并发会互相覆盖条目。
/// 下载则落不同文件名，天然可并行。所以并发只放在下载这一半。</para>
///
/// <para><b>为什么每批前后都要查磁盘</b>：GitHub runner 的磁盘写满之后，
/// 后续失败会伪装成"服务启动不了""解压失败"等各种样子，报告就废了。
/// 这里在**每次安装前**检查余量，不足就明确记 <see cref="SweepOutcome.SkippedNoDisk"/>。</para>
/// </summary>
public sealed class StoreSweepRunner
{
    private readonly ISweepExecutor _executor;
    private readonly Func<long> _freeBytes;
    private readonly SweepOptions _options;
    private readonly ILogger _logger;
    private readonly Action<SweepResult>? _onResult;

    /// <summary>构造调度器。</summary>
    /// <param name="executor">遍历执行器。</param>
    /// <param name="freeBytes">目标磁盘剩余字节数（注入以便测试）。</param>
    /// <param name="options">遍历参数。</param>
    /// <param name="logger">日志。</param>
    /// <param name="onResult">单条结果回调（用于实时打印/落盘）。</param>
    public StoreSweepRunner(
        ISweepExecutor executor,
        Func<long> freeBytes,
        SweepOptions options,
        ILogger logger,
        Action<SweepResult>? onResult = null)
    {
        _executor = executor;
        _freeBytes = freeBytes;
        _options = options;
        _logger = logger;
        _onResult = onResult;
    }

    /// <summary>执行整轮遍历。</summary>
    /// <param name="targets">全部目标。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>每条目标的结果（顺序可能因并发而与输入不同）。</returns>
    public async Task<IReadOnlyList<SweepResult>> RunAsync(
        IReadOnlyList<SweepTarget> targets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var plan = SweepPlanner.Plan(targets, _options);
        _logger.Information("商店遍历：{Count} 个目标 → {Batches} 批（小批并发 {N}，大服务阈值 {MB} MB）",
            targets.Count, plan.Count, Math.Max(1, _options.SmallConcurrency),
            _options.LargeThresholdBytes / (1024 * 1024));

        var results = new List<SweepResult>(targets.Count);
        Task<Dictionary<string, PackagePrefetchResult>>? pending = null;

        for (var i = 0; i < plan.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var batch = plan[i];

            // 本批的预取是**上一轮**启动的；这里同时把下一批的预取挂到后台，
            // 于是"本批测试"与"下一批下载"真正并行。
            var ownPrefetch = pending;
            pending = i + 1 < plan.Count ? PrefetchBatchAsync(plan[i + 1], ct) : null;

            var prefetched = ownPrefetch is null
                ? new Dictionary<string, PackagePrefetchResult>(StringComparer.Ordinal)
                : await ownPrefetch.ConfigureAwait(false);

            var batchResults = await RunBatchAsync(batch, prefetched, ct).ConfigureAwait(false);
            results.AddRange(batchResults);

            _logger.Information("第 {Index}/{Total} 批完成：通过 {Pass}/{Count}",
                i + 1, plan.Count, batchResults.Count(r => r.Passed), batchResults.Length);
        }

        return results;
    }

    // 一批内并发执行（批大小已由规划器按体积定好，这里不再额外限流）。
    private Task<SweepResult[]> RunBatchAsync(
        IReadOnlyList<SweepTarget> batch,
        Dictionary<string, PackagePrefetchResult> prefetched,
        CancellationToken ct)
        => Task.WhenAll(batch.Select(t => RunOneAsync(t, prefetched, ct)));

    private async Task<SweepResult> RunOneAsync(
        SweepTarget target,
        Dictionary<string, PackagePrefetchResult> prefetched,
        CancellationToken ct)
    {
        // 磁盘守卫：装一个包大致要"压缩包 + 解压后（约 2~3 倍）"的空间。
        var required = RequiredBytes(target);
        var free = _freeBytes();
        if (free < required)
        {
            var skipped = new SweepResult
            {
                Flag = target.Flag,
                Version = target.Version,
                Outcome = SweepOutcome.SkippedNoDisk,
                Detail = $"磁盘余量 {free / (1024 * 1024)} MB < 需要 {required / (1024 * 1024)} MB",
                Bytes = target.Bytes ?? 0,
            };
            _onResult?.Invoke(skipped);
            return skipped;
        }

        var prefetchedPath = prefetched.TryGetValue(target.Flag, out var p) && p.Succeeded
            ? p.LocalPath
            : null;

        var sw = Stopwatch.StartNew();
        SweepResult result;
        try
        {
            result = await _executor.RunAsync(target, prefetchedPath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 执行器本应自己兜住异常；这里是最后一道——一个模块炸掉不该终止整轮遍历。
            _logger.Error(ex, "遍历执行异常 {Flag}", target.Flag);
            result = new SweepResult
            {
                Flag = target.Flag,
                Version = target.Version,
                Outcome = SweepOutcome.InstallFailed,
                Detail = ex.Message,
                Bytes = target.Bytes ?? 0,
            };
        }

        result = result with { ElapsedMs = sw.ElapsedMilliseconds };
        _onResult?.Invoke(result);
        return result;
    }

    // 预取一批：并发下载（不同 URL 落不同文件，安全），任何一个失败都不影响其它。
    private async Task<Dictionary<string, PackagePrefetchResult>> PrefetchBatchAsync(
        IReadOnlyList<SweepTarget> batch, CancellationToken ct)
    {
        var map = new Dictionary<string, PackagePrefetchResult>(StringComparer.Ordinal);

        async Task<(string Flag, PackagePrefetchResult Result)> OneAsync(SweepTarget target)
        {
            try
            {
                if (_freeBytes() < RequiredBytes(target))
                    return (target.Flag, new PackagePrefetchResult { Error = "磁盘不足（预取跳过）" });
                var result = await _executor.PrefetchAsync(target, ct).ConfigureAwait(false);
                return (target.Flag, result);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (target.Flag, new PackagePrefetchResult { Error = ex.Message });
            }
        }

        var pairs = await Task.WhenAll(batch.Select(OneAsync)).ConfigureAwait(false);
        foreach (var (flag, result) in pairs)
            map[flag] = result;
        return map;
    }

    // 需要的磁盘空间：包体积 ×3（压缩包 + 解压后 2 倍量级）+ 200 MB 余量。
    private static long RequiredBytes(SweepTarget target)
    {
        const long headroom = 200L * 1024 * 1024;
        var bytes = target.Bytes ?? 0;
        return bytes <= 0 ? headroom : (bytes * 3) + headroom;
    }
}
