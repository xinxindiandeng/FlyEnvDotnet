using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;

namespace FlyEnv.Modules.Samples;

/// <summary>
/// M0 示例：声明式扩展（开发文档 M0 / 验收清单 4）。
/// 以 [ServiceModule] 声明，由 X7 生成注册表项；演示零进程声明式模块如何被加载与注册。
/// 注意：flag 必须与 [ServiceModule] 构造参数一致（P7 单一事实源）。
/// </summary>
[ServiceModule("sample-declarative", ModuleCategory.Other, IsService = false)]
public sealed class SampleDeclarativeModule : ServiceModuleBase
{
    /// <summary>模块标识（与 [ServiceModule] 声明保持一致）。</summary>
    public override ModuleFlag Flag => new ModuleFlag("sample-declarative");
}
