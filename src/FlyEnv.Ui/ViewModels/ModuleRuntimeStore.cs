using FlyEnv.Core.Errors;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 模块运行态薄门面：统一"已安装版本 → 启停 → 批量启停"。
/// 侧栏 / 模块页 / 总览 / 启动组共用同一份逻辑，避免各自解析版本、各自调仲裁。
/// 无状态、无 Avalonia 依赖，由各 VM 组合使用。
/// </summary>
public sealed class ModuleRuntimeStore
{
    private readonly ILifecycleCoordinator _lifecycle;
    private readonly IPackageStore _store;

    /// <summary>组合生命周期协调器与包索引存储。</summary>
    public ModuleRuntimeStore(ILifecycleCoordinator lifecycle, IPackageStore store)
    {
        _lifecycle = lifecycle;
        _store = store;
    }

    /// <summary>运行态登记（null=未运行）。</summary>
    public ServiceRuntimeEntry? Runtime(ModuleFlag flag) => _lifecycle.GetRuntimeState(flag);

    /// <summary>运行中的服务集合（状态栏/总览计数；由本门面唯一暴露，VM 不再直连协调器）。</summary>
    public IReadOnlyList<ServiceRuntimeEntry> RunningServices() => _lifecycle.RunningServices();

    /// <summary>已安装版本（降序；无=空集合）。</summary>
    public async Task<IReadOnlyList<string>> InstalledVersionsAsync(ModuleFlag flag, CancellationToken ct = default)
    {
        var entries = await _store.ListAsync(flag, ct).ConfigureAwait(true);
        return entries
            .Where(x => x.State == PackageState.Installed)
            .Select(x => x.Identity.Version)
            .OrderByDescending(v => v, FlyEnv.Core.Utilities.SemVersionComparer.Instance)
            .ToArray();
    }

    /// <summary>最新已安装版本（无=null）。</summary>
    public async Task<string?> LatestInstalledVersionAsync(ModuleFlag flag, CancellationToken ct = default)
        => (await InstalledVersionsAsync(flag, ct).ConfigureAwait(true)).FirstOrDefault();

    /// <summary>启动指定版本（经 A3 仲裁）。</summary>
    public Task<OperationResult> StartAsync(ModuleFlag flag, string version, CancellationToken ct = default)
        => _lifecycle.StartAsync(flag, version, OperationSource.User, ct);

    /// <summary>停止服务（经 A3 仲裁，整树终止）。</summary>
    public Task<OperationResult> StopAsync(ModuleFlag flag, CancellationToken ct = default)
        => _lifecycle.StopAsync(flag, OperationSource.User, ct);

    /// <summary>批量启停：未安装/未运行跳过；返回失败数（不中断）。</summary>
    public async Task<int> RunAllAsync(IReadOnlyList<ModuleFlag> flags, bool start, CancellationToken ct = default)
    {
        var failures = 0;
        foreach (var flag in flags)
        {
            var result = start
                ? await StartIfInstalledAsync(flag, ct).ConfigureAwait(true)
                : await StopIfRunningAsync(flag, ct).ConfigureAwait(true);
            if (result is { Succeeded: false })
                failures++;
        }
        return failures;
    }

    private async Task<OperationResult?> StartIfInstalledAsync(ModuleFlag flag, CancellationToken ct)
    {
        var version = await LatestInstalledVersionAsync(flag, ct).ConfigureAwait(true);
        return version is null ? null : await StartAsync(flag, version, ct).ConfigureAwait(true);
    }

    private async Task<OperationResult?> StopIfRunningAsync(ModuleFlag flag, CancellationToken ct)
        => Runtime(flag) is null ? null : await StopAsync(flag, ct).ConfigureAwait(true);
}
