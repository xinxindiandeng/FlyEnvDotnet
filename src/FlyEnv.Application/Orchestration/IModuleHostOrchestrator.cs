using FlyEnv.Core.Errors;

namespace FlyEnv.Application.Orchestration;

/// <summary>
/// ModuleHost 编排契约（开发文档 A1 / 架构 §12 孤儿治理）。
/// 负责拉起/心跳/回收 ModuleHost 与孤儿清扫。
/// </summary>
public interface IModuleHostOrchestrator
{
    /// <summary>拉起一个 ModuleHost（四引擎之一）。</summary>
    /// <param name="engine">引擎（aot/jit/script/declarative）。</param>
    /// <param name="manifestPath">清单路径。</param>
    /// <param name="token">一次性握手令牌（鉴权）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>宿主标识（hostId）。</returns>
    Task<OperationResult<string>> SpawnModuleHostAsync(string engine, string manifestPath, string token, CancellationToken ct);

    /// <summary>登记/刷新心跳（超时按策略重建）。</summary>
    /// <param name="hostId">宿主标识。</param>
    /// <param name="pid">进程 PID。</param>
    void RegisterHeartbeat(string hostId, int pid);

    /// <summary>
    /// 优雅排空并回收指定宿主（P4 结转 #5：通知 drain → 等在途完成/超时 → 强杀兜底）。
    /// </summary>
    /// <param name="hostId">宿主标识。</param>
    /// <param name="ct">取消令牌。</param>
    Task DrainAsync(string hostId, CancellationToken ct);

    /// <summary>
    /// 滚动替换（A10 / P5 步骤 2）：拉起新宿主 → 等握手就绪（首条心跳）→
    /// 就绪后 drain 旧宿主（在途任务完成，超时强杀）；未就绪 → 销毁新宿主保留旧实例。
    /// </summary>
    /// <param name="oldHostId">旧宿主标识（引擎/清单参数由此复用）。</param>
    /// <param name="newManifestPath">新清单路径（null=沿用旧宿主清单）。</param>
    /// <param name="newToken">新宿主握手令牌。</param>
    /// <param name="requiresProtocol">新宿主协议要求范围（null=不检查；如 "^1.1"）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>成功=新宿主标识；失败=旧实例原样保留（验收 P5-4）。</returns>
    Task<OperationResult<string>> ReplaceAsync(string oldHostId, string? newManifestPath, string newToken, string? requiresProtocol, CancellationToken ct);

    /// <summary>强制树杀指定 PID（孤儿治理）。</summary>
    /// <param name="pid">进程 PID。</param>
    /// <param name="ct">取消令牌。</param>
    Task ForceKillTreeAsync(int pid, CancellationToken ct);

    /// <summary>清扫心跳超时的残留宿主（对账）。</summary>
    /// <param name="ct">取消令牌。</param>
    Task CleanupOrphansAsync(CancellationToken ct);

    /// <summary>
    /// 内存超限检查（P4 结转 #5）：RSS 超策略阈值 → 优雅排空重启宿主（任务无损迁移）。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>本轮重启的宿主数（0=无超限或冷却中）。</returns>
    Task<int> EnforceMemoryLimitsAsync(CancellationToken ct);

    /// <summary>当前活动宿主标识列表。</summary>
    IReadOnlyList<string> ActiveHosts();
}
