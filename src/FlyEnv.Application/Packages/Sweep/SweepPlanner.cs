namespace FlyEnv.Application.Packages.Sweep;

/// <summary>
/// 分批规划：把遍历目标切成"可并发执行的一批一批"。
/// </summary>
/// <remarks>
/// <para><b>为什么按体积分档而不是一律并发</b>：GitHub 的 ubuntu-latest 是 4 核 / 16 GB 内存 /
/// 约 14 GB 可用磁盘。4 个 Elasticsearch 级别的服务同时启动（每个 JVM 默认就吃 1~2 GB），
/// 结果是 OOM kill 或整机 swap 卡死——失败的锅会被记到"服务有问题"头上，
/// 而真实原因是测试策略选错了。所以：</para>
/// <list type="bullet">
/// <item>小服务（&lt; 80 MB）：3~4 个一批，并发跑，把等待时间压掉；</item>
/// <item>大服务（≥ 80 MB）：独占一批，串行跑，一次只让它一个人吃资源。</item>
/// </list>
///
/// <para><b>为什么小批次排在大服务之前</b>：小服务多、快、失败原因单一，
/// 先跑完就能立刻给出"大部分服务是好的"这个结论；大服务少而慢，
/// 放最后即使超时也只影响它自己，不会拖垮整轮的反馈速度。</para>
///
/// <para>纯函数、不碰 IO —— 这样"分批是否正确"可以被确定性单测钉死，
/// 而不是靠跑一次真下载去观察。</para>
/// </remarks>
public static class SweepPlanner
{
    /// <summary>生成批次列表。</summary>
    /// <param name="targets">全部目标（顺序即声明顺序，规划会保持相对顺序）。</param>
    /// <param name="options">遍历参数。</param>
    /// <returns>批次列表；每批内可并发执行，批与批之间串行。</returns>
    public static IReadOnlyList<IReadOnlyList<SweepTarget>> Plan(
        IEnumerable<SweepTarget> targets, SweepOptions options)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(options);

        var all = targets.ToList();
        if (all.Count == 0)
            return Array.Empty<IReadOnlyList<SweepTarget>>();

        var batchSize = Math.Max(1, options.SmallConcurrency);
        var batches = new List<IReadOnlyList<SweepTarget>>();

        if (!options.OnlyLarge)
        {
            var small = all.Where(t => t.Size == SweepSizeClass.Small).ToList();
            for (var i = 0; i < small.Count; i += batchSize)
                batches.Add(small.GetRange(i, Math.Min(batchSize, small.Count - i)));
        }

        if (!options.OnlySmall)
        {
            foreach (var large in all.Where(t => IsSerialTarget(t, options)))
                batches.Add([large]);
        }

        return batches;
    }

    /// <summary>
    /// 该目标是否会进入串行批次（大服务，或 --only-large 下的体积未知目标）。
    /// 供规划与 CLI 计划展示共用，避免"计划打印小(并发)却按大包串行跑"的口径不一致。
    /// </summary>
    /// <param name="target">目标。</param>
    /// <param name="options">遍历参数。</param>
    /// <returns>进入串行批次返回 true。</returns>
    public static bool IsSerialTarget(SweepTarget target, SweepOptions options)
        => target.Size == SweepSizeClass.Large
           || (options.OnlyLarge && target.Bytes is null);

    /// <summary>
    /// 按体积给目标分档。
    /// </summary>
    /// <param name="target">目标（<see cref="SweepTarget.Bytes"/> 可为 null）。</param>
    /// <param name="thresholdBytes">大服务阈值。</param>
    /// <returns>分档结果。</returns>
    /// <remarks>
    /// 体积未知时按"小"处理：宁可多并一个，也不要因为拿不到 Content-Length 就把
    /// 所有服务都退化成串行（那会让整轮从 20 分钟变成 1 小时）。
    /// 代价是偶发一个大包被并进小批次——由 <see cref="SweepOptions.DiskBudgetBytes"/> 兜底。
    /// </remarks>
    public static SweepSizeClass Classify(SweepTarget target, long thresholdBytes)
        => target.Bytes is { } bytes && bytes >= thresholdBytes
            ? SweepSizeClass.Large
            : SweepSizeClass.Small;

    /// <summary>对整组目标应用分档（返回带 Size 的新目标，保持顺序）。</summary>
    /// <param name="targets">目标。</param>
    /// <param name="thresholdBytes">大服务阈值。</param>
    /// <returns>已分档的目标。</returns>
    public static IReadOnlyList<SweepTarget> Classify(
        IEnumerable<SweepTarget> targets, long thresholdBytes)
        => targets.Select(t => t with { Size = Classify(t, thresholdBytes) }).ToList();
}
