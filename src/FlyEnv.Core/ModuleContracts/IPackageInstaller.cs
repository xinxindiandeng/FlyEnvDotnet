using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Core.ModuleContracts;

/// <summary>
/// 包安装器接缝（P2 M1 / 分层 DIP）。
/// 模块层（M）不得依赖 Application，故在 Core 声明本接口；
/// Application 以 PackageManager 实现并注册，模块仅面向接口调用（P5 依赖倒置 / P12）。
/// </summary>
public interface IPackageInstaller
{
    /// <summary>枚举模块在线版本（合并多源，按版本去重）。</summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="platform">当前平台信息。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>在线版本项。</returns>
    Task<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(ModuleFlag flag, IPlatformInfo platform, CancellationToken ct);

    /// <summary>安装指定版本（下载→校验→解压→登记；A16 状态机）。</summary>
    /// <param name="item">待安装版本项。</param>
    /// <param name="flag">模块标识。</param>
    /// <param name="platform">当前平台信息。</param>
    /// <param name="progress">下载进度推送（可空）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>安装结果（Core 契约）。</returns>
    Task<InstallOutcome> InstallAsync(OnlineVersionItem item, ModuleFlag flag, IPlatformInfo platform, IProgress<DownloadProgress>? progress, CancellationToken ct);
}
