using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules;

/// <summary>
/// M0 模板：服务模块基类（开发文档 M0）。
/// 统一实现 IServiceModule 的契约默认行为；业务模块继承并覆写生命周期。
/// 注意（P0 边界）：StartAsync/StopAsync 默认不执行任何服务操作（真实启停在 P3，A3）；
/// 本基类仅提供骨架与声明式扩展的零进程占位能力。
/// 注册由 [ServiceModule] 特性经 X7 源生成完成（见 FlyEnv.Modules.Generated.ModuleCatalogGenerated），
/// 实现 P7 单一事实源，替代原始 FlyEnv 的 BaseManager if-else 分发链。
/// </summary>
public abstract class ServiceModuleBase : IServiceModule
{
    /// <summary>模块标识（须与 [ServiceModule] 特性的 flag 一致）。</summary>
    public abstract ModuleFlag Flag { get; }

    /// <summary>支持的平台（默认全桌面平台；可覆写以匹配 [ServiceModule] 声明）。</summary>
    public virtual IReadOnlyList<PlatformId> SupportedPlatforms => new[] { PlatformId.Windows, PlatformId.Linux, PlatformId.MacOS };

    /// <summary>配置文件清单（默认空）。</summary>
    public virtual IReadOnlyList<FileRef> GetConfigFiles(SoftInstalled? version) => Array.Empty<FileRef>();

    /// <summary>日志文件清单（默认空）。</summary>
    public virtual IReadOnlyList<FileRef> GetLogFiles(SoftInstalled? version) => Array.Empty<FileRef>();

    /// <summary>
    /// 启动服务（P0 占位：不执行真实启动，仅流式回报终态）。
    /// 真实实现（P3/A3）将在此拉起/附加服务进程并回报进度。
    /// </summary>
    public virtual async IAsyncEnumerable<OperationEvent> StartAsync(
        SoftInstalled version,
        StartContext ctx,
        [EnumeratorCancellation] CancellationToken ct)
    {
        // 决策：P0 边界——不执行启停（开发文档 §1 不做项）。
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    /// <summary>
    /// 停止服务（P0 占位：不执行真实停止）。
    /// </summary>
    public virtual async IAsyncEnumerable<OperationEvent> StopAsync(
        SoftInstalled version,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }
}
