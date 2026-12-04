using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;

namespace FlyEnv.Application.Packages;

/// <summary>
/// 包安装器适配器（P2 M1 / IPackageInstaller 的 Application 实现）。
/// 委托 PackageManager（A16 状态机：下载→校验→解压→登记），
/// 供模块层经 Core 接口调用（保持 M→C 分层，模块不依赖 Application）。
/// </summary>
public sealed class PackageInstallerAdapter : IPackageInstaller
{
    private readonly PackageManager _manager;

    /// <summary>构造适配器。</summary>
    /// <param name="manager">软件包管理器（A16）。</param>
    public PackageInstallerAdapter(PackageManager manager) => _manager = manager;

    /// <inheritdoc />
    public Task<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(ModuleFlag flag, IPlatformInfo platform, CancellationToken ct)
        => _manager.FetchVersionsAsync(flag, platform, ct);

    /// <inheritdoc />
    public async Task<InstallOutcome> InstallAsync(OnlineVersionItem item, ModuleFlag flag, IPlatformInfo platform, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var result = await _manager.InstallAsync(item, flag, platform, progress, ct).ConfigureAwait(false);
        return new InstallOutcome
        {
            Succeeded = result.Succeeded,
            Error = result.Error,
            ExtractDir = result.ExtractDir,
        };
    }
}
