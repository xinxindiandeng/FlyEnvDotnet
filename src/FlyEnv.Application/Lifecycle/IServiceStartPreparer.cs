using FlyEnv.Core.Errors;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PlatformProfiles;

namespace FlyEnv.Application.Lifecycle;

/// <summary>
/// 启动前准备上下文：服务正式拉起之前，模块特有的「把运行前置条件补齐」所需要的全部信息。
/// </summary>
/// <param name="Flag">模块标识。</param>
/// <param name="Version">目标版本。</param>
/// <param name="InstallRoot">安装根（包解压目录，即 {root} 的渲染结果）。</param>
/// <param name="Section">当前平台节（已按 win/linux/macos 解析）。</param>
public sealed record ServiceStartContext(
    ModuleFlag Flag, string Version, string InstallRoot, PlatformSection Section);

/// <summary>
/// 启动前置准备钩子（模块特有逻辑的唯一入口）。
///
/// 存在理由（2026-12-03 对齐上游 FlyEnv 时确认）：平台档案能表达「用哪个可执行文件、带什么参数」，
/// 但表达不了「首次启动要先初始化数据目录」「配置文件不存在要先按模板生成」这类**一次性副作用**。
/// 把这些塞进 LifecycleCoordinator 会变成按模块名分支的 if 墙；做成钩子则：
/// 生命周期编排保持通用，模块差异各归各处，未注册钩子的模块行为完全不变。
///
/// 契约：实现必须**幂等**——每次启动都会调用，重复执行不得破坏已有用户配置。
/// </summary>
public interface IServiceStartPreparer
{
    /// <summary>负责的模块。</summary>
    ModuleFlag Flag { get; }

    /// <summary>
    /// 补齐启动前置条件。失败时返回带错误信封的失败结果，启动流程据此中止（不拉起半配置的服务）。
    /// </summary>
    /// <param name="context">准备上下文。</param>
    /// <param name="ct">取消令牌。</param>
    Task<OperationResult> PrepareAsync(ServiceStartContext context, CancellationToken ct);
}
