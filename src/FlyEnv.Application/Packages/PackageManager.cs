using System.Globalization;
using System.IO;
using System.Linq;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.ValueObjects;
using FlyEnv.Application.Events;
using FlyEnv.Infrastructure;
using FlyEnv.Infrastructure.Compression;
using FlyEnv.Infrastructure.Download;
using FlyEnv.Infrastructure.Platform;
using Serilog;

namespace FlyEnv.Application.Packages;

/// <summary>
/// 软件包管理编排（A16 / 验收清单 1-8 / 状态机）。
/// 流程：源查询 → 下载 → 校验 → 解压 → 登记；镜像 failover；校验失败清理；状态广播。
/// 依赖 Core 契约（IDownloadService 等），实现由基础设施注入（P5 依赖倒置）。
/// </summary>
public sealed class PackageManager
{
    private readonly ISourceRegistry _registry;
    private readonly IDownloadService _download;
    private readonly IPackageStore _store;
    private readonly SafeArchiveExtractor _extractor;
    private readonly IPathConfiguration _paths;
    private readonly IEventBus _events;
    private readonly DiffUpdater _diffUpdater;
    private readonly IUserNotifier? _notifier;

    /// <summary>构造软件包管理器（构造快，无 IO）。</summary>
    /// <param name="registry">源注册表。</param>
    /// <param name="download">下载传输（I11）。</param>
    /// <param name="store">包索引存储（I10）。</param>
    /// <param name="extractor">安全解压（I11）。</param>
    /// <param name="paths">路径配置（I3）。</param>
    /// <param name="events">事件总线（A5）。</param>
    /// <param name="diffUpdater">差分更新器（P7，仅拉取差异文件）。</param>
    /// <param name="notifier">本地通知通道（null=不发通知，等价于接入前行为）。</param>
    public PackageManager(
        ISourceRegistry registry,
        IDownloadService download,
        IPackageStore store,
        SafeArchiveExtractor extractor,
        IPathConfiguration paths,
        IEventBus events,
        DiffUpdater diffUpdater,
        IUserNotifier? notifier = null)
    {
        _registry = registry;
        _download = download;
        _store = store;
        _extractor = extractor;
        _paths = paths;
        _events = events;
        _diffUpdater = diffUpdater;
        _notifier = notifier;
    }

    /// <summary>查询模块在线版本（合并多源，按 version 去重，首个命中优先）。</summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="platform">当前平台信息。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>合并去重后的在线版本列表。</returns>
    public async Task<IReadOnlyList<OnlineVersionItem>> FetchVersionsAsync(ModuleFlag flag, IPlatformInfo platform, CancellationToken ct)
    {
        var query = PackageQuery.From(flag, platform);
        var results = new List<OnlineVersionItem>();
        foreach (var source in _registry.Resolve(flag))
        {
            try
            {
                var before = results.Count;
                results.AddRange(await source.FetchVersionsAsync(query, ct).ConfigureAwait(false));
                TraceDebug($"[pkg] source={source.SourceId} returned {results.Count - before} items");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // 单源失败不中断整体（降级链）；广播错误事件供 UI 提示。
                TraceDebug($"[pkg] source={source.SourceId} EXCEPTION {ex.GetType().Name}: {ex.Message}");
                await _events.PublishAsync(new PackageEvent { Kind = PackageEventKinds.FetchError, Message = ex.Message }, ct).ConfigureAwait(false);
            }
        }

        TraceDebug($"[pkg] fetch merged {results.Count} items for {flag.Name}");
        return results.DistinctBy(i => i.Version).ToList(); // 去重，首个命中优先
    }

    // 预编译方式：仅 DEBUG 构建编译（Release 调用点被剔除，零运行时开销）。
    [System.Diagnostics.Conditional("DEBUG")]
    private static void TraceDebug(string message) => Serilog.Log.Debug("{Msg}", message);

    /// <summary>
    /// 只下载、不解压、**不改索引**（供流水线预取：测当前服务的同时把下一个包拉下来）。
    /// </summary>
    /// <param name="item">待下载的在线版本项。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>预取结果（成功时 <see cref="PackagePrefetchResult.LocalPath"/> 可直接交给 <see cref="InstallAsync"/>）。</returns>
    /// <remarks>
    /// 为什么不复用 <see cref="InstallAsync"/> 做预取：安装会读改写 PackageIndex，
    /// 而索引的读改写**没有加锁**（PackageStore 是"读全量 → 改 → 写全量"）。
    /// 两个安装并发执行会互相覆盖条目，表现为"装成功了但列表里少一个"。
    /// 下载则不同：不同 URL 落到不同文件名，天然可以并行。所以预取只做下载这一半。
    /// </remarks>
    public async Task<PackagePrefetchResult> PrefetchAsync(OnlineVersionItem item, CancellationToken ct)
    {
        // AllowUnverified：在线源（OneEnv 接口 / 自定义模板）只给 url+version，没有哈希可比，
        // 这里**显式放行**（下载层会记一条 Warning）。以前靠 Verifier 把 null 当成"通过"，
        // 那等于所有商店安装都在"未校验"状态却看不出来；现在默认 fail-closed，放行必须写在调用点。
        var request = new DownloadRequest { Item = item, DestinationDir = _paths.DownloadsDir, AllowUnverified = true };
        var dl = await _download.DownloadAsync(request, null, ct).ConfigureAwait(false);
        return dl.Succeeded
            ? new PackagePrefetchResult { Succeeded = true, LocalPath = dl.LocalPath }
            : new PackagePrefetchResult { Error = dl.Error ?? string.Empty };
    }

    /// <summary>安装流程（状态机：Downloading→Downloaded→Installed / Failed）。</summary>
    /// <param name="item">待安装在线版本项。</param>
    /// <param name="flag">模块标识。</param>
    /// <param name="platform">当前平台信息。</param>
    /// <param name="progress">下载进度推送。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="localPackagePath">
    /// 已下载好的本地压缩包（<see cref="PrefetchAsync"/> 的产物）。非空且文件存在时跳过网络下载，
    /// 直接进入解压。用于「测试当前服务的同时预取下一个包」的流水线——见 <c>StoreSweepRunner</c>。
    /// </param>
    /// <returns>安装结果。</returns>
    public async Task<PackageInstallResult> InstallAsync(
        OnlineVersionItem item, ModuleFlag flag, IPlatformInfo platform,
        IProgress<DownloadProgress>? progress, CancellationToken ct, string? localPackagePath = null)
    {
        var identity = BuildIdentity(item, flag, platform);
        await _store.RegisterAsync(State(identity, PackageState.Downloading, item.Url, null, null), ct).ConfigureAwait(false);
        await _events.PublishAsync(new PackageEvent { Kind = PackageEventKinds.Downloading, IdentityKey = identity.IdentityKey }, ct).ConfigureAwait(false);

        DownloadResult dl;
        if (!string.IsNullOrWhiteSpace(localPackagePath) && File.Exists(localPackagePath))
        {
            // 预取命中：不再走网络。这里刻意不重新校验哈希——预取用的就是同一个
            // DownloadService（含校验），重复校验只是把几 GB 的包再算一遍 SHA256。
            var size = new FileInfo(localPackagePath).Length;
            progress?.Report(new DownloadProgress
            {
                Url = item.Url, ReceivedBytes = size, TotalBytes = size, Completed = true,
            });
            dl = new DownloadResult { LocalPath = localPackagePath, Succeeded = true };
        }
        else
        {
            // 同 PrefetchAsync：源不提供哈希 → 显式放行，而不是让校验器假装通过。
            var request = new DownloadRequest { Item = item, DestinationDir = _paths.DownloadsDir, AllowUnverified = true };
            dl = await _download.DownloadAsync(request, progress, ct).ConfigureAwait(false);
        }

        if (!dl.Succeeded)
        {
            await MarkFailedAsync(identity, ct, dl.Error).ConfigureAwait(false);
            await NotifyAsync(NotificationLevel.Error, ApplicationStrings.NotifyInstallFailed,
                flag.Name, item.Version, dl.Error ?? string.Empty, flag,
                $"pkg.failed:{flag.Name}:{item.Version}", ct).ConfigureAwait(false);
            return new PackageInstallResult { Succeeded = false, Error = dl.Error };
        }

        // 下载+校验通过（DownloadService 内校验），推进 Downloaded。
        await _store.RegisterAsync(State(identity, PackageState.Downloaded, item.Url, dl.LocalPath, null), ct).ConfigureAwait(false);
        await _events.PublishAsync(new PackageEvent { Kind = PackageEventKinds.Downloaded, IdentityKey = identity.IdentityKey }, ct).ConfigureAwait(false);

        var extractDir = Path.Combine(_paths.ModulesDir, flag.Name, item.Version);
        try
        {
            _extractor.Extract(dl.LocalPath, extractDir, ct, DeriveRawFileName(item.Url)); // 同步解压（IO 密集，体量可控）
        }
        catch (Exception ex)
        {
            await MarkFailedAsync(identity, ct, ex.Message).ConfigureAwait(false);
            await NotifyAsync(NotificationLevel.Error, ApplicationStrings.NotifyInstallFailed,
                flag.Name, item.Version, ex.Message, flag,
                $"pkg.failed:{flag.Name}:{item.Version}", ct).ConfigureAwait(false);
            return new PackageInstallResult { Succeeded = false, Error = ex.Message };
        }

        await _store.RegisterAsync(State(identity, PackageState.Installed, item.Url, dl.LocalPath, extractDir), ct).ConfigureAwait(false);

        // I3 平台陷阱：macOS 清除 quarantine（非 macOS 空操作）；Windows 提示 Defender 首扫。
        if (platform.Id == PlatformId.MacOS)
            new QuarantineClearer().Clear(extractDir);
        if (platform.Id == PlatformId.Windows)
            Log.Information(InfrastructureStrings.DefenderFirstScan);

        await _events.PublishAsync(new PackageEvent { Kind = PackageEventKinds.Installed, IdentityKey = identity.IdentityKey }, ct).ConfigureAwait(false);

        // 安装完成通知：这是用户唯一「不用盯着界面也知道装好了」的通道。
        // 放在 Installed 广播之后——先落事实，再通知，避免「通知说装好了但索引还没写」。
        await NotifyAsync(NotificationLevel.Success, ApplicationStrings.NotifyInstallDone,
            flag.Name, item.Version, extractDir, flag,
            $"pkg.installed:{flag.Name}:{item.Version}", ct).ConfigureAwait(false);
        return new PackageInstallResult { Succeeded = true, ExtractDir = extractDir };
    }

    /// <summary>
    /// 差分安装（P7 验收 5 / 下载分流）：仅下载新增/变更文件，未变文件本地复用。
    /// 不可差分（无旧版本清单）时返回 Succeeded=false（IsDiff=false），调用方回退全量 InstallAsync。
    /// </summary>
    /// <param name="installedManifest">已安装版本清单（可为 null，表示无从差分）。</param>
    /// <param name="installedExtractDir">已安装版本解压目录（本地复用未变文件）。</param>
    /// <param name="targetManifest">目标版本清单。</param>
    /// <param name="target">目标版本项（其 Url 作差分文件基址）。</param>
    /// <param name="flag">模块标识。</param>
    /// <param name="platform">当前平台信息。</param>
    /// <param name="progress">下载进度推送。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>安装结果（含差分标识与已下载字节数）。</returns>
    public async Task<PackageInstallResult> InstallDiffAsync(
        PackageManifest? installedManifest,
        string installedExtractDir,
        PackageManifest targetManifest,
        OnlineVersionItem target,
        ModuleFlag flag,
        IPlatformInfo platform,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        var identity = BuildIdentity(target, flag, platform);
        await _store.RegisterAsync(State(identity, PackageState.Downloading, target.Url, null, null), ct).ConfigureAwait(false);
        await _events.PublishAsync(new PackageEvent { Kind = PackageEventKinds.Downloading, IdentityKey = identity.IdentityKey }, ct).ConfigureAwait(false);

        var extractDir = Path.Combine(_paths.ModulesDir, flag.Name, target.Version);
        var diff = await _diffUpdater.ApplyAsync(
            installedManifest, installedExtractDir, targetManifest, target.Url, extractDir, progress, ct).ConfigureAwait(false);

        if (!diff.IsDiff)
        {
            // 不可差分 → 交由调用方回退全量安装（不登记 Failed）。
            await _store.RegisterAsync(State(identity, PackageState.Failed, target.Url, null, null), ct).ConfigureAwait(false);
            return new PackageInstallResult { Succeeded = false, Error = "diff not applicable" };
        }

        if (!diff.Succeeded)
        {
            await MarkFailedAsync(identity, ct, diff.Error).ConfigureAwait(false);
            return new PackageInstallResult { Succeeded = false, Error = diff.Error };
        }

        await _store.RegisterAsync(State(identity, PackageState.Installed, target.Url, null, extractDir), ct).ConfigureAwait(false);
        await _events.PublishAsync(new PackageEvent { Kind = PackageEventKinds.Installed, IdentityKey = identity.IdentityKey }, ct).ConfigureAwait(false);
        return new PackageInstallResult { Succeeded = true, ExtractDir = extractDir };
    }

    /// <summary>列出已登记包（flag=null 全量）。</summary>
    public Task<IReadOnlyList<PackageIndexEntry>> ListAsync(ModuleFlag? flag, CancellationToken ct)
        => _store.ListAsync(flag, ct);

    /// <summary>按标识解析包条目。</summary>
    /// <param name="id">包标识。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>条目或 null。</returns>
    public Task<PackageIndexEntry?> ResolveAsync(PackageIdentity id, CancellationToken ct)
        => _store.ResolveAsync(id, ct);

    /// <summary>移除已登记包（A16 状态机关联操作）。</summary>
    /// <param name="id">包标识（App+Os+Arch+Libc+Version）。</param>
    /// <param name="ct">取消令牌。</param>
    public Task RemoveAsync(PackageIdentity id, CancellationToken ct)
        => _store.RemoveAsync(id, ct);

    /// <summary>
    /// 卸载某个已安装版本：**删掉解压目录** + 移除索引登记 + 广播 uninstalled。
    /// </summary>
    /// <param name="id">包标识。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>操作结果（路径不托管、删除失败都返回失败——不做"删一半"）。</returns>
    /// <remarks>
    /// 为什么不能只删索引：解压目录还在，<c>ModuleInstallProbe</c> 仍判"已安装"，
    /// 配置/日志页签不消失、磁盘空间也不回收——这是上一版"卸载"的真实行为。
    /// 只删**托管目录**：必须是 paths.modules 的严格子目录，且路径链上没有符号链接。
    /// 上游对同一件事还有二次 inode 校验与确认令牌，这里保留最要命的两道（边界 + 链接）：
    /// 桌面应用里"删错目录"不可逆，而多一道 inode 校验挡不住人为误操作。
    /// 下载缓存（zip）刻意保留：重装不必再下一遍，包管理页也还能看到"已下载"。
    /// </remarks>
    public async Task<OperationResult> UninstallAsync(PackageIdentity id, CancellationToken ct)
    {
        var entry = await _store.ResolveAsync(id, ct).ConfigureAwait(false);
        if (entry is null)
        {
            return Fail("pkg.uninstall.notFound",
                string.Format(CultureInfo.InvariantCulture, "package not registered: {0}", id.IdentityKey));
        }

        if (!string.IsNullOrWhiteSpace(entry.ExtractDir))
        {
            // 删前校验：校验与删除之间目录可能被替换，所以这里是"最后一道"，不是"唯一一道"。
            if (!ManagedVersionPath.IsManaged(_paths.ModulesDir, entry.ExtractDir, out var reason))
            {
                return Fail("pkg.uninstall.unsafePath",
                    string.Format(CultureInfo.InvariantCulture, "refused to delete {0}: {1}", entry.ExtractDir, reason));
            }

            try
            {
                Directory.Delete(entry.ExtractDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 目录被占用（服务还在跑 / 文件被编辑器打开）时如实报错，别把索引删掉留个孤儿目录。
                return Fail("pkg.uninstall.deleteFailed", ex.Message);
            }

            TryRemoveEmptyModuleDir(entry.ExtractDir);
        }

        await _store.RemoveAsync(id, ct).ConfigureAwait(false);
        await _events.PublishAsync(
            new PackageEvent { Kind = PackageEventKinds.Uninstalled, IdentityKey = id.IdentityKey }, ct)
            .ConfigureAwait(false);
        return OperationResult.Ok();
    }

    // 版本目录删掉后模块目录空了就一并收掉：否则 <modules>/<flag> 会长期留一个空壳。
    // 只在"确实为空"时删，且必须是 modules 根的子目录——不做任何递归猜测。
    private void TryRemoveEmptyModuleDir(string extractDir)
    {
        try
        {
            var parent = Path.GetDirectoryName(extractDir);
            if (parent is null || !ManagedVersionPath.IsStrictDescendant(_paths.ModulesDir, parent))
                return;
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 收空目录失败不影响卸载结果：版本目录已经删掉了。
        }
    }

    private static OperationResult Fail(string code, string message)
        => OperationResult.Fail(new ErrorEnvelope { Code = new ErrorCode(code), Message = message });

    // 发本地通知（未注入通道时静默跳过）。
    // 决策：通知失败不影响安装结果——事实（包索引）已登记，通知只是告知；
    // 把通知异常当安装失败会把成功操作误报成失败。
    private async Task NotifyAsync(
        NotificationLevel level, string format, string module, string version, string detail,
        ModuleFlag flag, string key, CancellationToken ct)
    {
        if (_notifier is null)
            return;
        try
        {
            await _notifier.NotifyAsync(new UserNotification
            {
                Level = level,
                Title = level == NotificationLevel.Success
                    ? ApplicationStrings.NotifyTitleInstallDone
                    : ApplicationStrings.NotifyTitleInstallFailed,
                Message = string.Format(CultureInfo.CurrentCulture, format, module, version, detail),
                Flag = flag,
                Key = key,
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warning(ex, "安装通知发送失败 {Flag} {Version}", flag.Name, version);
        }
    }

    private async Task MarkFailedAsync(PackageIdentity id, CancellationToken ct, string? error)
    {
        var existing = await _store.ResolveAsync(id, ct).ConfigureAwait(false);
        await _store.RegisterAsync(new PackageIndexEntry
        {
            Identity = id,
            State = PackageState.Failed,
            ZipPath = existing?.ZipPath ?? string.Empty,
            Sha256 = existing?.Sha256,
            Url = existing?.Url ?? string.Empty,
        }, ct).ConfigureAwait(false);
        await _events.PublishAsync(new PackageEvent { Kind = PackageEventKinds.Failed, IdentityKey = id.IdentityKey, Message = error ?? string.Empty }, ct).ConfigureAwait(false);
    }

    private static PackageIndexEntry State(PackageIdentity id, PackageState state, string url, string? zip, string? extract)
        => new() { Identity = id, State = state, Url = url, ZipPath = zip ?? string.Empty, ExtractDir = extract ?? string.Empty };

    private static PackageIdentity BuildIdentity(OnlineVersionItem item, ModuleFlag flag, IPlatformInfo platform)
        => BuildIdentity(flag, item.Version, platform);

    // 单文件包（composer.phar / mkcert / frankenphp）落盘名取 URL 的 basename：
    // 下载缓存名为了防并发覆盖会插入 URL 短哈希（mkcert-1a2b3c4d.exe），
    // 那不是用户认得的名字，也匹配不上 binLayout。
    private static string? DeriveRawFileName(string url)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.AbsolutePath
            : url.Split('?', 2)[0];
        var name = Path.GetFileName(path);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>由模块标识、版本号、平台构造包标识（供 CLI/上层复用，避免重复拼装）。</summary>
    /// <param name="flag">模块标识。</param>
    /// <param name="version">版本号。</param>
    /// <param name="platform">平台信息。</param>
    /// <returns>包标识。</returns>
    public static PackageIdentity BuildIdentity(ModuleFlag flag, string version, IPlatformInfo platform)
        => new() { App = flag, Os = platform.Id, Arch = platform.Arch, Libc = platform.Libc, Version = version };
}
