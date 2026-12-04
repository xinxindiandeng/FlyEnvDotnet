using System.Globalization;
using System.Runtime.CompilerServices;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Modules;

/// <summary>
/// 可安装模块基类（P2 M1 第④步「组合 ServiceModuleBase」）。
/// 统一实现 IInstallableModule：版本枚举与安装均委托 Core 契约 IPackageInstaller
/// （Application 以 PackageManager 实现，P5 依赖倒置；模块零业务分支）。
/// 安装流程以流式 OperationEvent 回报进度（与 IServiceModule 启停流一致）。
/// </summary>
public abstract class InstallableModuleBase : ServiceModuleBase, IInstallableModule
{
    private readonly IPackageInstaller _installer;
    private readonly IPlatformInfo _platform;

    /// <summary>构造可安装模块基类。</summary>
    /// <param name="installer">包安装器（A16 适配器）。</param>
    /// <param name="platform">当前平台信息。</param>
    protected InstallableModuleBase(IPackageInstaller installer, IPlatformInfo platform)
    {
        _installer = installer;
        _platform = platform;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<OnlineVersionItem> FetchOnlineVersionsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        // 决策：委托 A16 合并多源并去重（模块不自建下载，P7/P12）。
        var items = await _installer.FetchVersionsAsync(Flag, _platform, ct).ConfigureAwait(false);
        foreach (var item in items)
            yield return item;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<OperationEvent> InstallAsync(string version, [EnumeratorCancellation] CancellationToken ct)
    {
        var versions = await _installer.FetchVersionsAsync(Flag, _platform, ct).ConfigureAwait(false);
        var target = versions.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            yield return new OperationEvent
            {
                Step = "install",
                Kind = OperationEventKind.Error,
                Message = string.Format(CultureInfo.CurrentCulture, ModulesStrings.VersionNotFound, version),
                Progress = 0,
            };
            yield break;
        }

        yield return new OperationEvent
        {
            Step = "download",
            Kind = OperationEventKind.Started,
            Message = string.Format(CultureInfo.CurrentCulture, ModulesStrings.Start, Flag.Name, version),
            Progress = 0,
        };

        var outcome = await _installer.InstallAsync(target, Flag, _platform, null, ct).ConfigureAwait(false);
        yield return new OperationEvent
        {
            Step = "install",
            Kind = outcome.Succeeded ? OperationEventKind.Completed : OperationEventKind.Error,
            Message = outcome.Succeeded
                ? string.Format(CultureInfo.CurrentCulture, ModulesStrings.Done, outcome.ExtractDir)
                : string.Format(CultureInfo.CurrentCulture, ModulesStrings.Failed, outcome.Error),
            Progress = 100,
        };
    }
}
