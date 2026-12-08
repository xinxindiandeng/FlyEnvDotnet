using System.Net;
using System.Net.Sockets;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.PlatformProfiles;
using FlyEnv.Infrastructure.Platform;
using Serilog;

namespace FlyEnv.Application.Packages.Sweep;

/// <summary>
/// 真实遍历执行器：装 → 起 → 探 → 停 → 拆。
///
/// <para><b>"探活"探的是什么</b>：不是"进程还在"就算过。一个只会打印用法就退出的
/// 可执行文件（典型的 <c>php.exe</c> 裸跑）也能"启动成功"一瞬间，然后退出；
/// 一个监听端口写错的服务进程活着但不服务。所以判定要两条：</para>
/// <list type="number">
/// <item>跨过观察窗口后进程仍存活（排除秒退）；</item>
/// <item>档案声明的端口**确实在 listen**（排除"活着但不干活"）。</item>
/// </list>
/// <para>第二条只在档案声明了端口时检查——没声明端口的模块（CLI 型工具）没有可探的端口。</para>
///
/// <para><b>为什么安装/移除要串行</b>：包索引是"读全量 → 改 → 写全量"。互斥已经在
/// <c>PackageStore</c> 里按索引文件路径做掉了（2026-12-09 下沉，见该类注释）；
/// 这里保留 <see cref="_indexGate"/> 是为了另一件事：让"读索引 → 算出要删哪些 → 删"这一串成为原子动作，
/// 否则中途插进别人的写，就会按过期快照删条目。下载可以并发，这一段不行。</para>
/// </summary>
public sealed class ServiceSweepExecutor : ISweepExecutor, IDisposable
{
    private readonly PackageManager _manager;
    private readonly ILifecycleCoordinator _lifecycle;
    private readonly PlatformProfileIndex _profiles;
    private readonly IPlatformInfo _platform;
    private readonly ILogger _logger;
    private readonly SweepOptions _options;
    private readonly PlatformProfileResolver _resolver = new();

    // 索引读改写无锁 → 安装/移除必须串行（见类注释）。
    private readonly SemaphoreSlim _indexGate = new(1, 1);

    /// <summary>构造执行器。</summary>
    /// <param name="manager">包管理器。</param>
    /// <param name="lifecycle">生命周期协调器。</param>
    /// <param name="profiles">平台档案索引。</param>
    /// <param name="platform">当前平台。</param>
    /// <param name="options">遍历参数。</param>
    /// <param name="logger">日志。</param>
    public ServiceSweepExecutor(
        PackageManager manager,
        ILifecycleCoordinator lifecycle,
        PlatformProfileIndex profiles,
        IPlatformInfo platform,
        SweepOptions options,
        ILogger logger)
    {
        _manager = manager;
        _lifecycle = lifecycle;
        _profiles = profiles;
        _platform = platform;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<PackagePrefetchResult> PrefetchAsync(SweepTarget target, CancellationToken ct)
        => target.Item is null
            ? Task.FromResult(new PackagePrefetchResult { Error = "缺少在线版本项" })
            : _manager.PrefetchAsync(target.Item, ct);

    /// <inheritdoc />
    public async Task<SweepResult> RunAsync(SweepTarget target, string? localPackagePath, CancellationToken ct)
    {
        var flag = new ModuleFlag(target.Flag);
        if (target.Item is null || string.IsNullOrWhiteSpace(target.Version))
            return Fail(target, SweepOutcome.NoVersion, "源里没有可用版本");

        var ports = ResolvePorts(flag);

        // 1. 安装（索引写入串行）
        PackageInstallResult install;
        await _indexGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            install = await _manager
                .InstallAsync(target.Item, flag, _platform, null, ct, localPackagePath)
                .ConfigureAwait(false);
        }
        finally
        {
            _indexGate.Release();
        }

        if (!install.Succeeded)
            return Fail(target, SweepOutcome.InstallFailed, install.Error ?? "安装失败", ports);

        try
        {
            // 工具型模块（git/composer/mkcert…）：装得上、解得开就算通过。
            // 启动它们只会得到"打印用法后退出"，那是一条**假失败**——
            // 把假失败塞进报告，会让真正的问题被淹没。
            if (!target.IsService)
            {
                return new SweepResult
                {
                    Flag = target.Flag,
                    Version = target.Version,
                    Outcome = SweepOutcome.Passed,
                    Detail = "工具型：仅验证下载与解压（不启动）",
                    Bytes = target.Bytes ?? 0,
                    Ports = ports,
                };
            }

            // 有些服务在无人值守环境根本起不来（缺 Java/Erlang、缺用户项目配置）。
            // 档案显式声明 skipSmokeStart=true：只验证安装，报告 SKIP 而不是 FAIL。
            if (ResolveSection(flag) is { SkipSmokeStart: true } manual)
            {
                return new SweepResult
                {
                    Flag = target.Flag,
                    Version = target.Version,
                    Outcome = SweepOutcome.SkippedManual,
                    Detail = "启动需要外部依赖或用户配置，遍历仅验证安装与解压",
                    Bytes = target.Bytes ?? 0,
                    Ports = manual.Ports ?? Array.Empty<int>(),
                };
            }

            // 2. 启动
            var start = await _lifecycle
                .StartAsync(flag, target.Version, OperationSource.User, ct)
                .ConfigureAwait(false);
            if (!start.Succeeded)
                return Fail(target, SweepOutcome.StartFailed, start.Error?.Message ?? "启动失败", ports);

            // 3. 探活：先跨过观察窗口（进程必须稳定存活），再对声明端口做轮询。
            //    轮询上界由档案 startupGraceSeconds 放宽：JVM 类服务（elasticsearch 实测约 40s）
            //    冷启动慢，6 秒窗口会把「慢」误判成「缺陷」。
            var probeError = await WaitForReadyAsync(flag, ports, ct).ConfigureAwait(false);
            if (probeError is not null)
                return Fail(target, SweepOutcome.ProbeFailed, probeError, ports);

            // 4. 停止（失败也算遍历失败：停不掉的服务在真实使用里同样不可接受）
            var stop = await _lifecycle.StopAsync(flag, OperationSource.User, ct).ConfigureAwait(false);
            if (!stop.Succeeded)
                return Fail(target, SweepOutcome.ProbeFailed, stop.Error?.Message ?? "停止失败", ports);

            return new SweepResult
            {
                Flag = target.Flag,
                Version = target.Version,
                Outcome = SweepOutcome.Passed,
                Bytes = target.Bytes ?? 0,
                Ports = ports,
            };
        }
        finally
        {
            // 5. 清理：无论成功失败都把产物拆掉，否则跑几十个服务必然撑爆 runner 磁盘。
            await CleanupAsync(flag, target, ct).ConfigureAwait(false);
        }
    }

    // 探活：观察窗口内进程必须存活；声明了端口则轮询到 max(观察窗, 档案宽限) 为止。
    // 返回 null=就绪；否则是给报告用的失败原因。
    private async Task<string?> WaitForReadyAsync(ModuleFlag flag, IReadOnlyList<int> ports, CancellationToken ct)
    {
        var grace = ResolveSection(flag)?.StartupGraceSeconds ?? 0;
        var window = TimeSpan.FromSeconds(Math.Max(_options.LivenessSeconds, grace));
        var started = System.Diagnostics.Stopwatch.StartNew();

        if (_options.LivenessSeconds > 0)
            await Task.Delay(TimeSpan.FromSeconds(_options.LivenessSeconds), ct).ConfigureAwait(false);

        while (true)
        {
            var runtime = _lifecycle.GetRuntimeState(flag);
            if (runtime is null)
                return "启动后进程已退出（观察窗口内）";

            if (ports.Count == 0)
                return null; // 没有可探的端口：观察窗内存活即可（工具型服务/无网络服务）。

            if (await AnyPortListeningAsync(ports, ct).ConfigureAwait(false))
                return null;

            if (started.Elapsed >= window)
                return $"进程存活（pid={runtime.Pid}）但端口 {string.Join(",", ports)} 在 {window.TotalSeconds:0} 秒内均未监听";

            await Task.Delay(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
        }
    }

    // 档案声明的端口（未声明/档案缺失 → 空，表示"没有可探的端口"）。
    private IReadOnlyList<int> ResolvePorts(ModuleFlag flag)
        => ResolveSection(flag)?.Ports ?? Array.Empty<int>();

    private PlatformSection? ResolveSection(ModuleFlag flag)
    {
        var profile = _profiles.TryResolve(flag);
        return profile is null ? null : _resolver.Resolve(profile, _platform, out _);
    }

    // 端口探活：连得上就算在听。逐端口短超时（500ms），任一成功即通过。
    private static async Task<bool> AnyPortListeningAsync(IReadOnlyList<int> ports, CancellationToken ct)
    {
        foreach (var port in ports)
        {
            try
            {
                using var client = new TcpClient();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 单端口超时 → 试下一个（不是整体取消）
            }
            catch (SocketException)
            {
                // 连不上 → 试下一个
            }
        }
        return false;
    }

    // 拆产物：先删索引条目（串行），再删磁盘（解压目录 + 压缩包）。
    private async Task CleanupAsync(ModuleFlag flag, SweepTarget target, CancellationToken ct)
    {
        await _indexGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        List<PackageIndexEntry> mine = [];
        try
        {
            // 读与删放进同一个临界区：先读后删之间若插进别人的写，删的就是过期快照。
            // （索引自身的读写互斥在 PackageStore；这里的 gate 只负责本执行器的"读+删"原子性。）
            var entries = await _manager.ListAsync(flag, ct).ConfigureAwait(false);
            mine = entries
                .Where(e => string.Equals(e.Identity.Version, target.Version, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var entry in mine)
                await _manager.RemoveAsync(entry.Identity, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 索引没清掉也不放弃磁盘回收：runner 的磁盘是稀缺资源，而"目录已删、条目还在"
            // 这种不一致由 PackageReconciler 在下次启动对账时清掉。这里只如实记警告。
            _logger.Warning(ex, "遍历清理：移除索引条目失败 {Flag}", flag.Name);
        }
        finally
        {
            _indexGate.Release();
        }

        if (_options.KeepArtifacts)
            return;

        foreach (var entry in mine)
        {
            DeleteDirectory(entry.ExtractDir, flag.Name);
            DeleteFile(entry.ZipPath, flag.Name);
        }
    }

    // 删除目录：刚停下的进程、杀软首扫都可能还持有句柄。Windows 上这两种情况分别表现为
    // IOException（共享冲突）与 UnauthorizedAccessException（Defender 锁住新装的 exe），
    // 都必须重试——实测只重试 IOException 时，caddy 的 caddy.exe 被首扫锁住，整个目录留在盘上。
    // 退避 300ms×n，最多约 8.4s（Defender 首扫大二进制可超过 4s）；仍失败只记警告
    // （遍历结论不受清理影响，但不能静默堆磁盘）。
    private void DeleteDirectory(string path, string flag)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        const int attempts = 8;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < attempts)
            {
                Thread.Sleep(300 * attempt);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warning("遍历清理：删除解压目录失败 {Flag} {Path}: {Error}", flag, path, ex.Message);
            }
        }
    }

    private void DeleteFile(string path, string flag)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            _logger.Warning("遍历清理：删除压缩包失败 {Flag} {Path}: {Error}", flag, path, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.Warning("遍历清理：删除压缩包被拒绝 {Flag} {Path}: {Error}", flag, path, ex.Message);
        }
    }

    private static SweepResult Fail(
        SweepTarget target, SweepOutcome outcome, string detail, IReadOnlyList<int>? ports = null)
        => new()
        {
            Flag = target.Flag,
            Version = target.Version,
            Outcome = outcome,
            Detail = detail,
            Bytes = target.Bytes ?? 0,
            Ports = ports ?? Array.Empty<int>(),
        };

    /// <inheritdoc />
    public void Dispose() => _indexGate.Dispose();
}
