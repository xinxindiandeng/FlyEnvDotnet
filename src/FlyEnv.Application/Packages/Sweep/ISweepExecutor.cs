using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Application.Packages.Sweep;

/// <summary>
/// 遍历执行器：真正"把服务装起来、跑一下、再拆掉"的那一半。
/// </summary>
/// <remarks>
/// 抽成接口的理由：<see cref="StoreSweepRunner"/> 负责的是**调度**
/// （分批 / 预取 / 磁盘守卫），这部分逻辑必须在没有网络、没有真实包的条件下被确定性单测；
/// 而"装+起+探+停"必然要碰真实文件和进程。把两者分开，调度可以快测，执行器可以慢跑。
/// </remarks>
public interface ISweepExecutor
{
    /// <summary>只下载、不安装（供流水线预取）。</summary>
    /// <param name="target">目标。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>预取结果。</returns>
    Task<PackagePrefetchResult> PrefetchAsync(SweepTarget target, CancellationToken ct);

    /// <summary>安装 → 启动 → 探活 → 停止 → 清理。</summary>
    /// <param name="target">目标。</param>
    /// <param name="localPackagePath">已预取的本地包路径（null=现场下载）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>结论。</returns>
    Task<SweepResult> RunAsync(SweepTarget target, string? localPackagePath, CancellationToken ct);
}
