namespace FlyEnv.Core.Updates;

/// <summary>
/// 灰度分桶（A8 / P5 步骤 4，验收 5）。
/// 按稳定机器标识哈希分桶：命中 rolloutPercentage 桶才更新（未配置=全量）。
/// 纯函数、无依赖，便于确定性与契约测试。
/// </summary>
public static class Rollout
{
    /// <summary>
    /// 判定给定机器是否命中灰度桶。
    /// </summary>
    /// <param name="machineId">稳定机器标识（同机各进程一致）。</param>
    /// <param name="percentage">灰度百分比 [0,100]；100=全量，0=不发布。</param>
    /// <returns>true=命中桶（应更新）。</returns>
    public static bool InRollout(string machineId, int percentage)
        => (int)(StableHash(machineId) % 100) < Math.Clamp(percentage, 0, 100);

    /// <summary>
    /// 稳定机器标识（FNV-1a 哈希同机恒定；供灰度分桶与测试注入）。
    /// </summary>
    public static string MachineId() => Environment.MachineName.Trim().ToLowerInvariant();

    // FNV-1a 64 位哈希：稳定、无分配、跨平台一致（不依赖随机种子）。
    private static ulong StableHash(string value)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offsetBasis;
        foreach (var c in value)
        {
            hash ^= c;
            hash *= prime;
        }
        return hash;
    }
}