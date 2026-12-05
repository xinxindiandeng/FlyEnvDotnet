using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Core.Lifecycle;

/// <summary>
/// 服务操作种类（开发文档 A3 生命周期仲裁）。
/// 区分 Start/Stop/Restart 以驱动不同的单飞策略与审计级别。
/// </summary>
public enum ServiceOperationKind
{
    /// <summary>启动服务。</summary>
    Start,

    /// <summary>停止服务。</summary>
    Stop,

    /// <summary>重启服务（= Stop + Start，非幂等，失败只上报）。</summary>
    Restart,

    /// <summary>暂停服务（挂起进程，不释放端口、不丢内存状态）。</summary>
    Pause,

    /// <summary>恢复服务（从挂起点继续，不重启进程）。</summary>
    Resume,
}

/// <summary>
/// 运行中操作快照（开发文档 A3 / 验收清单 3）。
/// 供 UI/MCP 查询「当前谁在做什么」；不可变，经 CAS 发布（P8）。
/// </summary>
public sealed record OperationSnapshot
{
    /// <summary>目标模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>操作种类（Start/Stop/Restart）。</summary>
    public ServiceOperationKind Kind { get; init; }

    /// <summary>操作来源（UI/MCP/Watchdog/System）。</summary>
    public OperationSource Source { get; init; }

    /// <summary>操作开始时间（UTC）。</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>目标版本（Stop 时可为空）。</summary>
    public string Version { get; init; } = string.Empty;
}

/// <summary>
/// 服务运行态登记条目（开发文档 A11 运行态登记 / 验收清单 1）。
/// 启动成功后登记：PID + 版本 + 状态 + 启动时间；停止后移除。
/// 第一步为内存态（P3 后续接入持久化与启动对账）。
/// ponytail: 持久化与 PID 文件留 P3 第 4 步（A11 完整对账），此处先内存。
/// </summary>
public sealed record ServiceRuntimeEntry
{
    /// <summary>模块标识。</summary>
    public ModuleFlag Flag { get; init; }

    /// <summary>运行版本。</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>根进程 PID（SpawnTreeAsync 返回值；进程树父节点）。</summary>
    public int Pid { get; init; }

    /// <summary>当前运行状态。</summary>
    public ServiceRunState State { get; init; }

    /// <summary>启动时间（UTC）。</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>安装根（解压目录，供停止/对账定位）。</summary>
    public string InstallPath { get; init; } = string.Empty;

    /// <summary>声明的监听端口（P4 结转 A11；来自档案 ports 声明，空=未声明）。</summary>
    public IReadOnlyList<int> Ports { get; init; } = Array.Empty<int>();
}

/// <summary>
/// 运行态存储契约（A11 运行态登记 / P3 第 4 步）。
/// 持久化 ServiceRuntimeEntry 到 &lt;runpath&gt;/runtime/&lt;flag&gt;.json，
/// 供启动对账（重启后恢复运行态或清理孤儿 PID 文件）。
/// </summary>
public interface IRuntimeStore
{
    /// <summary>保存运行态条目（启动成功后调用，覆写同名文件）。</summary>
    /// <param name="entry">运行态条目。</param>
    /// <param name="ct">取消令牌。</param>
    Task SaveAsync(ServiceRuntimeEntry entry, CancellationToken ct);

    /// <summary>移除运行态条目（停止成功后调用，删除 PID 文件）。</summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="ct">取消令牌。</param>
    Task RemoveAsync(ModuleFlag flag, CancellationToken ct);

    /// <summary>加载全部持久化的运行态条目（启动对账用）。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>运行态条目列表（可能含已死进程，由协调器对账判定）。</returns>
    Task<IReadOnlyList<ServiceRuntimeEntry>> LoadAllAsync(CancellationToken ct);
}

/// <summary>启动对账结果（A11，重启后恢复/清理统计）。</summary>
public sealed record RuntimeReconcileResult
{
    /// <summary>恢复的运行态数量（进程仍存活，已重新登记）。</summary>
    public int Adopted { get; init; }

    /// <summary>清理的孤儿 PID 文件数量（进程已死，文件已删）。</summary>
    public int Cleaned { get; init; }
}

/// <summary>
/// 生命周期协调器契约（开发文档 A3 / P3 验收清单 3）。
/// 五来源（UI/MCP/托盘/定时/Watchdog）全部经此；按 service:{flag} 单飞（FLY1007）。
/// 时序：Acquire gate → 查包安装 → 渲染启动命令 → SpawnTree → 登记 PID → 广播 ServiceStatusChanged。
/// 失败：非幂等不重试，上报真实状态（清理已启动部分）。
/// </summary>
/// <summary>
/// 运行态查询（窄接口，ISP）：监控/诊断等只读消费方依赖此接口而非完整协调器。
/// </summary>
public interface IRuntimeStateLookup
{
    /// <summary>查询某模块运行态登记（null=未运行）。</summary>
    ServiceRuntimeEntry? GetRuntimeState(ModuleFlag flag);
}

public interface ILifecycleCoordinator : IRuntimeStateLookup
{
    /// <summary>
    /// 启动指定模块的指定版本（单飞仲裁，并发请求被合并）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="version">目标版本（须已安装于 paths.modules）。</param>
    /// <param name="source">操作来源（审计用）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果（成功=已拉起进程树并登记；失败=未安装/已在运行/启动异常）。</returns>
    Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct);

    /// <summary>
    /// 停止指定模块（单飞仲裁；按登记 PID 树杀）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="source">操作来源。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果（成功=进程树已终止并移除登记；失败=未运行/树杀异常）。</returns>
    Task<OperationResult> StopAsync(ModuleFlag flag, OperationSource source, CancellationToken ct);

    /// <summary>
    /// 重启指定模块（Stop + Start；非幂等，失败只上报不重试）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="version">目标版本。</param>
    /// <param name="source">操作来源。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果。</returns>
    Task<OperationResult> RestartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct);

    /// <summary>
    /// 版本切换（A4 / 验收清单 4）：停止当前运行版本 → 启动目标版本。
    /// 非幂等：任一步失败即返回（不回滚到旧版本，上报真实状态由用户决策）。
    /// 新版本须已安装；未安装返回 notInstalled。
    /// ponytail: 全局快照 shim/原子替换（LayeredSnapshot CAS 广播）留 P3 后续，此处先 Stop+Start 切换。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="newVersion">目标版本（须已安装）。</param>
    /// <param name="source">操作来源。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果（成功=已切换到新版本并运行；失败=未安装/启动异常）。</returns>
    Task<OperationResult> SwitchVersionAsync(ModuleFlag flag, string newVersion, OperationSource source, CancellationToken ct);

    /// <summary>
    /// 暂停服务（挂起进程树根进程，不释放端口、不丢内存状态）。
    ///
    /// 与 <see cref="StopAsync"/> 的区别是**事实**区别：暂停后进程还在（PID 不变），
    /// 端口仍被占着，恢复后从原处继续；停止后进程消失、端口释放。
    /// 未运行返回 notRunning；已暂停再暂停返回 alreadyPaused（幂等边界，不重复挂起）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="source">操作来源。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果（成功=进程已被挂起并广播 Paused）。</returns>
    Task<OperationResult> PauseAsync(ModuleFlag flag, OperationSource source, CancellationToken ct);

    /// <summary>
    /// 恢复服务（从挂起点继续）。
    /// 未运行返回 notRunning；未暂停返回 notPaused（避免对正常运行的服务发 SIGCONT 这类无意义信号）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="source">操作来源。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果（成功=进程已恢复调度并广播 Running）。</returns>
    Task<OperationResult> ResumeAsync(ModuleFlag flag, OperationSource source, CancellationToken ct);

    /// <summary>
    /// 查询某模块是否正忙（存在运行中操作：Starting/Stopping 状态）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <returns>true=有操作进行中（应拒绝新请求或排队）。</returns>
    bool IsBusy(ModuleFlag flag);

    /// <summary>
    /// 全部运行中操作快照（供 UI/MCP 展示「当前活动操作」）。
    /// </summary>
    /// <returns>操作快照列表（不可变副本）。</returns>
    IReadOnlyList<OperationSnapshot> ActiveOperations();

    /// <summary>
    /// 全部运行中服务快照（供 UI 服务管理页/X4 展示）。
    /// </summary>
    /// <returns>运行态条目列表（不可变副本）。</returns>
    IReadOnlyList<ServiceRuntimeEntry> RunningServices();

    /// <summary>
    /// 标记崩溃终态（A12 专用）：移除运行态登记 + 广播 Crashed。
    /// 看门狗放弃重启后调用，保证运行态与真实进程一致（死 PID 不再占用「运行中」语义）。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="ct">取消令牌。</param>
    Task MarkCrashedAsync(ModuleFlag flag, CancellationToken ct);

    /// <summary>
    /// 启动对账（A11 / 验收清单 5）：扫描持久化 PID 文件，
    /// 进程仍存活 → 恢复运行态（Adopted）；进程已死 → 清理孤儿文件。
    /// 在宿主启动时调用一次，保证重启后运行态与真实进程一致。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>对账结果（恢复数 + 清理数）。</returns>
    Task<RuntimeReconcileResult> ReconcileAsync(CancellationToken ct);
}
