using System.Globalization;
using System.Text.Json;
using FlyEnv.Application.Events;
using FlyEnv.Application.Json;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Orchestration;
using FlyEnv.Application.Snapshot;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.Localization;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Storage;

namespace FlyEnv.Application.Updates;

/// <summary>
/// 更新编排契约（开发文档 A8 / P5 步骤 1）。
/// L0 配置快照热更（秒级生效）与 L1 资产原子替换（失败回滚）；
/// L2/L3（扩展与官方包 draining 滚动）与 L4（Velopack）后续步骤在此扩展。
/// </summary>
public interface IUpdateOrchestrator
{
    /// <summary>
    /// L0 配置热更：热更 key 即时进快照（CAS）并广播 ConfigChanged；
    /// 非热更 key 仅持久化（下次启动生效）。全部变更原子落盘 config.json。
    /// </summary>
    /// <param name="changes">配置变更集。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>应用结果（含需重启键列表，验收 P5-1）。</returns>
    Task<OperationResult<L0Result>> ApplyL0Async(ConfigChangeSet changes, CancellationToken ct);

    /// <summary>
    /// L1 资产原子替换：校验源 → 备份旧目录 → staging 目录切换（原子）→
    /// 内存态应用（语言包重注册）；任一环节失败恢复备份（验收 P5-2）。
    /// </summary>
    /// <param name="package">资产包描述。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果。</returns>
    Task<OperationResult> ApplyL1Async(AssetPackage package, CancellationToken ct);

    /// <summary>
    /// L2/L3 滚动更新（A10）：新版本前置校验（已安装/协议兼容）→
    /// L2 宿主级（新宿主握手就绪→旧宿主 draining）/ L3 服务级（优雅切换+失败自动回滚）→
    /// 回滚点修剪（保留最近 2 版本包）；与 L0 经同一互斥闸串行（draining 期间配置冻结，验收 P5-7）。
    /// </summary>
    /// <param name="package">更新包描述。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果（失败=旧实例原样保留，验收 P5-4）。</returns>
    Task<OperationResult> ApplyL2L3Async(UpdatePackage package, CancellationToken ct);

    /// <summary>
    /// L4 核心更新（Velopack 无损重启）：核心包原子替换（.bak 回滚点）→
    /// 标记重启待定（H1 秒级重开；托管服务独立进程，重启无损=对账恢复，验收 P5-6）。
    /// 与 L0/L2/L3 经同一互斥闸串行（核心更新期间配置与其他更新冻结）。
    /// </summary>
    /// <param name="package">核心包描述。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>应用结果（RestartPending=true 表示已就绪待重开；失败=旧核心保留）。</returns>
    Task<OperationResult<CoreUpdateResult>> ApplyL4Async(CorePackage package, CancellationToken ct);

    /// <summary>
    /// 回滚（A8 / P5 步骤 4，验收 4/9）：从回滚点（已安装版本，排除当前运行版本取最高）
    /// 切回旧版本；失败保留现状 + 回滚失败审计。无回滚点 → fail-closed。
    /// </summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="source">操作来源（A3 仲裁）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>成功=回滚后的版本；失败=现状保留。</returns>
    Task<OperationResult<string>> RollbackAsync(ModuleFlag flag, OperationSource source, CancellationToken ct);
}
