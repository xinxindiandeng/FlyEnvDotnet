using System.Collections.Concurrent;
using System.Globalization;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Errors;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Core.Platform;
using FlyEnv.Core.PlatformProfiles;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Privileges;
using Serilog;

namespace FlyEnv.Application.Lifecycle;

/// <summary>
/// 生命周期协调器（开发文档 A3 / P3 验收清单 3）。
/// 五来源（UI/MCP/托盘/定时/Watchdog）全部经此；按 service:{flag} 单飞（FLY1007），
/// 禁止双重启动。时序：Acquire gate → 查包安装 → 渲染启动命令 → SpawnTree →
/// 登记 PID → 广播 ServiceStatusChanged。失败：非幂等不重试，上报真实状态。
/// </summary>
public sealed partial class LifecycleCoordinator : ILifecycleCoordinator
{
    // 运行态登记：flag → 条目（PID/版本/状态）。启动成功登记，停止移除。
    // ponytail: 内存态，P3 第 4 步接入 PID 文件持久化与启动对账。
    private readonly ConcurrentDictionary<ModuleFlag, ServiceRuntimeEntry> _runtime = new();

    // 运行中操作：flag → 快照（Starting/Stopping 期间占位，供 IsBusy 判定）。
    private readonly ConcurrentDictionary<ModuleFlag, OperationSnapshot> _activeOps = new();

    // 事件版本号（单调递增，供消费方去重；DomainEvent.Version）。
    private long _eventVersion;

    private readonly IKeyedLock _gate;
    private readonly IEventBus _events;
    private readonly ICommandExecutor _executor;
    private readonly IPackageStore _store;
    private readonly PlatformProfileIndex _profiles;
    private readonly EnvironmentContributionRegistry _envContributions;
    private readonly IRuntimeStore _runtimeStore;
    private readonly IPlatformInfo _platform;
    private readonly PlatformProfileResolver _resolver = new();
    private readonly ILogger _logger;
    private readonly RuntimeReconciler _reconciler;
    private readonly string? _shimsDir;

    // 模块特有的启动前置准备（按 Flag 索引；未注册的模块跳过，行为与接入前完全一致）。
    private readonly IReadOnlyDictionary<string, IServiceStartPreparer> _preparers;

    // 端口特权探针（Linux rootless）：启动前判定能否绑定档案声明的特权端口。
    // null = 不判定（既有行为）；宿主装配见 DesktopBootstrapper / CLI Program。
    private readonly IPortPrivilegeProbe? _portPrivileges;

    // 启动存活自检窗口（FUNC-01）：SpawnTree 后等待该窗口再复查根进程存活。
    // 秒退/路径错的服务在此被识别，杜绝「UI 显示运行中但真实进程不在」。
    // 测试注入 TimeSpan.Zero 跳过等待（仅复查一次）；null=默认 500ms。
    private static readonly TimeSpan DefaultLivenessWindow = TimeSpan.FromMilliseconds(500);
    private readonly TimeSpan _livenessWindow;

    // graceful 停止后的「等进程真退出」窗口：admin 命令返回 0 只代表**信号已送达**，
    // 进程本身可能还要几十毫秒到几秒才退（nginx -s quit 是异步的）。
    // 实测故障（2026-12-04）：不等退出就返回 → 紧接的 Start 让新 nginx 写好 logs/nginx.pid，
    // 随后老 master 退出时**无条件 unlink** 该文件 → 之后 `nginx -s quit` 找不到 pid 文件、
    // 退出码 1、白白回退树杀（日志里的「graceful 停止返回 1」）。窗口内没退则回退树杀。
    // 测试注入 TimeSpan.Zero 完全跳过等待（Stub 的 WaitForExitAsync 是常驻语义，等不到）。
    private static readonly TimeSpan DefaultStopExitWindow = TimeSpan.FromSeconds(5);
    private readonly TimeSpan _stopExitWindow;

    /// <summary>
    /// 构造协调器（全部依赖构造注入，P5 依赖倒置）。
    /// </summary>
    /// <param name="gate">按 flag 单飞的键锁。</param>
    /// <param name="events">事件总线。</param>
    /// <param name="executor">命令执行器。</param>
    /// <param name="store">包索引存储。</param>
    /// <param name="profiles">平台档案索引。</param>
    /// <param name="envContributions">环境贡献注册表。</param>
    /// <param name="runtimeStore">运行态存储。</param>
    /// <param name="platform">平台信息。</param>
    /// <param name="logger">日志。</param>
    /// <param name="shimsDir">shim 目录（P4 结转 A4/I5；null=不写 shim，测试可省）。</param>
    /// <param name="livenessWindow">启动存活自检窗口（null=默认 500ms；测试传 TimeSpan.Zero 仅复查一次）。</param>
    /// <param name="preparers">模块启动前置准备钩子（null=无，等价于接入前行为）。</param>
    /// <param name="stopExitWindow">graceful 停止后等待进程真退出的窗口（null=默认 5s；测试传 TimeSpan.Zero 跳过）。</param>
    /// <param name="suspender">进程挂起实现（null=未接入，Pause/Resume 明确失败；见 Pause 分部注释）。</param>
    /// <param name="notifier">本地通知通道（null=不发通知）。</param>
    /// <param name="portPrivileges">端口特权探针（null=不做特权端口判定，等价于接入前行为）。</param>
    public LifecycleCoordinator(
        IKeyedLock gate,
        IEventBus events,
        ICommandExecutor executor,
        IPackageStore store,
        PlatformProfileIndex profiles,
        EnvironmentContributionRegistry envContributions,
        IRuntimeStore runtimeStore,
        IPlatformInfo platform,
        ILogger logger,
        string? shimsDir = null,
        TimeSpan? livenessWindow = null,
        IEnumerable<IServiceStartPreparer>? preparers = null,
        TimeSpan? stopExitWindow = null,
        IProcessSuspender? suspender = null,
        IUserNotifier? notifier = null,
        IPortPrivilegeProbe? portPrivileges = null)
    {
        _gate = gate;
        _events = events;
        _executor = executor;
        _store = store;
        _profiles = profiles;
        _envContributions = envContributions;
        _runtimeStore = runtimeStore;
        _platform = platform;
        _logger = logger;
        _shimsDir = shimsDir;
        _livenessWindow = livenessWindow ?? DefaultLivenessWindow;
        _stopExitWindow = stopExitWindow ?? DefaultStopExitWindow;
        _suspender = suspender;
        _notifier = notifier;
        _portPrivileges = portPrivileges;
        // 键统一小写：ModuleFlag 的相等性是否区分大小写不应影响钩子命中（档案里写过 "Mysql"/"mysql"）。
        _preparers = (preparers ?? Enumerable.Empty<IServiceStartPreparer>())
            .GroupBy(p => p.Flag.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _reconciler = new RuntimeReconciler(events, runtimeStore, logger);
    }

    /// <inheritdoc />
    public async Task<OperationResult> StartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
    {
        // 单飞：按 service:{flag} 串行化，并发请求在 gate 排队（FLY1007）。
        // AcquireAsync 异步获取锁，Releaser 实现 IDisposable 同步释放（不跨 await）。
        using var releaser = await _gate.AcquireAsync(ServiceKey(flag), ct).ConfigureAwait(false);

        // 决策：已在运行直接拒绝（幂等性边界——不重复启动已在跑的服务）。
        if (_runtime.ContainsKey(flag))
            return Fail("app.service.alreadyRunning", ApplicationStrings.ServiceAlreadyRunning, flag.Name, version);

        // 登记操作快照（IsBusy=true 窗口），finally 移除防泄漏。
        _activeOps[flag] = new OperationSnapshot
        {
            Flag = flag, Kind = ServiceOperationKind.Start, Source = source,
            StartedAt = DateTimeOffset.UtcNow, Version = version,
        };
        try
        {
            return await StartCoreAsync(flag, version, ct).ConfigureAwait(false);
        }
        finally
        {
            _activeOps.TryRemove(flag, out _);
        }
    }

    // 启动核心：查包安装 → 解析档案 → 渲染 bin → SpawnTree → 登记 → 广播。
    private async Task<OperationResult> StartCoreAsync(ModuleFlag flag, string version, CancellationToken ct)
    {
        // 1. 包→服务联动（验收清单 9）：仅已安装包可启用。
        var entry = await ResolveInstalledAsync(flag, version, ct).ConfigureAwait(false);
        if (entry is null)
            return Fail("app.service.notInstalled", ApplicationStrings.ServiceNotInstalled, flag.Name, version);

        // 2. 解析平台档案 + 当前平台节（复用 PlatformProfileResolver，I3 libc 校验）。
        var profile = _profiles.TryResolve(flag);
        if (profile is null)
            return Fail("app.service.profileMissing", ApplicationStrings.ServiceProfileMissing, flag.Name);

        var section = _resolver.Resolve(profile, _platform, out var errors);
        if (section is null)
            return Fail("app.service.profileMissing", ApplicationStrings.ServiceProfileMissing, flag.Name);

        // 3. 渲染启动命令：binLayout 是候选列表，取第一个真实存在的入口。
        var binPath = ServiceBinPath.RenderExisting(entry.ExtractDir, section.BinLayout);
        if (binPath is null)
        {
            var expected = ServiceBinPath.DescribeExpected(entry.ExtractDir, section.BinLayout);
            var layout = ServiceBinPath.DescribeLayout(entry.ExtractDir);
            _logger.Warning("可执行文件不存在 {Flag} v{Version}: 期望={Bin} 实际={Layout}", flag.Name, version, expected, layout);
            return Fail("app.service.binMissing", ApplicationStrings.ServiceBinMissing, flag.Name, expected, layout);
        }

        // 3-pre. 若档案用 startCommand 指定了另一个常驻入口（如 postgres 而非 pg_ctl），
        //         同样要在启动前校验存在，避免把 Process.Start 的含糊错误抛给用户。
        var execPath = string.IsNullOrWhiteSpace(section.StartCommand)
            ? binPath
            : ServiceBinPath.RenderSingle(entry.ExtractDir, section.StartCommand);
        if (string.IsNullOrWhiteSpace(execPath) || !File.Exists(execPath))
        {
            var layout = ServiceBinPath.DescribeLayout(entry.ExtractDir);
            _logger.Warning("启动入口不存在 {Flag} v{Version}: 期望={Bin} 实际={Layout}", flag.Name, version, execPath, layout);
            return Fail("app.service.binMissing", ApplicationStrings.ServiceBinMissing, flag.Name, execPath ?? "(空)", layout);
        }
        var startBinary = execPath!;

        // 3a. 模块特有的启动前置准备（幂等）。失败即中止——不拉起「半配置」的服务，
        //     否则表现为服务起来了但不干活（php.exe 打印用法、mysqld 找不到数据目录），
        //     比明确失败更难排查。
        if (_preparers.TryGetValue(flag.Name, out var preparer))
        {
            var prepared = await preparer
                .PrepareAsync(new ServiceStartContext(flag, version, entry.ExtractDir, section), ct)
                .ConfigureAwait(false);
            if (!prepared.Succeeded)
            {
                _logger.Warning("启动前置准备失败 {Flag} v{Version}: {Code} {Message}",
                    flag.Name, version, prepared.Error?.Code.Code, prepared.Error?.Message);
                return prepared;
            }
        }

        // 3b. 渲染启动参数（{root} 占位符），与 binLayout 同一套渲染语义。
        var startArgs = ServiceBinPath.RenderArguments(entry.ExtractDir, section.StartArguments);

        // 3c. 端口特权门禁（Linux rootless）：档案声明了 &lt; ip_unprivileged_port_start 的端口时，
        //     普通用户 bind() 直接 EACCES。不拦的话表现是「进程秒退 + 一行 bind() failed」，
        //     与「配置写错」几乎无法区分——这正是把它前移到启动前的原因。
        //     判定无副作用（只读 sysctl 与文件能力位），因此可以每次都跑。
        if (_portPrivileges is not null)
        {
            var decision = _portPrivileges.Evaluate(section.Ports, startBinary);
            if (!decision.CanStart)
            {
                _logger.Warning("端口特权不足 {Flag} 端口={Ports} 分界线={Start}: {Detail}",
                    flag.Name, string.Join(",", decision.PrivilegedPorts), decision.UnprivilegedPortStart, decision.Detail);
                return Fail("app.service.privilegedPortNeedsGrant", ApplicationStrings.ServicePrivilegedPortNeedsGrant,
                    flag.Name, string.Join(", ", decision.PrivilegedPorts), decision.SuggestedCommand ?? string.Empty);
            }
        }

        // 4. 渲染环境注入（I5）：模块 PATH 段前置 + 私有变量注入子进程。
        var env = EnvRenderer.Render(_envContributions.Resolve(flag), entry.ExtractDir);

        // 4a. 依赖模块的环境（档案 Requires）：RabbitMQ 的 erl.exe / ERLANG_HOME 在 Erlang
        //     模块的安装根里，不在自己包里。不合并的话 rabbitmq-server.bat 找不到运行时，
        //     只能要求用户自己装 Erlang 并配 PATH。依赖未安装就跳过（让子进程自己报错）。
        foreach (var required in section.Requires ?? Array.Empty<string>())
        {
            var requiredFlag = new ModuleFlag(required);
            var requiredEntry = await ResolveLatestInstalledAsync(requiredFlag, ct).ConfigureAwait(false);
            if (requiredEntry is null)
            {
                _logger.Warning("依赖模块未安装，跳过环境注入 {Flag} 依赖={Required}", flag.Name, required);
                continue;
            }

            var requiredEnv = EnvRenderer.Render(_envContributions.Resolve(requiredFlag), requiredEntry.ExtractDir, env);
            // 依赖渲染只带回 PATH + 它自己的变量；本模块的私有变量必须保留，故合并而非替换。
            foreach (var (key, value) in requiredEnv)
                env[key] = value;
        }

        // 5. 拉起进程树（SpawnTreeAsync 不等待退出，返回根 PID）。
        //    带一个 stderr 尾巴：秒退时子进程自己那几行是唯一可信的原因来源，
        //    没有它就只剩「启动后立即退出」这句无信息量的话（实测踩过：CI 上排查 nginx 全靠猜）。
        var stderrTail = new BoundedTextTail(2048);
        int pid;
        try
        {
            pid = await _executor.SpawnTreeAsync(new CommandRequest
            {
                FileName = startBinary,
                Arguments = startArgs,
                WorkingDirectory = entry.ExtractDir,
                Environment = env,
                StderrTail = stderrTail,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "启动失败 {Flag}", flag.Name);
            return Fail("app.service.startFailed", ApplicationStrings.ServiceStartFailed, flag.Name, ex.Message);
        }

        // 5a. 启动存活自检（FUNC-01）：进程须跨过存活窗口仍存活才视为 Running。
        // 秒退（bin 路径错/启动即崩/依赖缺失）在此识别，返回明确失败而非虚假成功；
        // 已拉起的进程若在窗口内退出则无需清理（进程已自灭）。
        if (_livenessWindow > TimeSpan.Zero)
            await Task.Delay(_livenessWindow).ConfigureAwait(false);
        if (!_executor.IsProcessAlive(pid))
        {
            var reason = DescribeStderrTail(stderrTail);
            _logger.Warning("服务启动后立即退出 {Flag} v{Version} pid={Pid} 子进程输出={Reason}",
                flag.Name, version, pid, reason);
            return Fail("app.service.exitedAfterStart", ApplicationStrings.ServiceExitedAfterStart, flag.Name, reason);
        }

        // 5. 登记运行态 + 持久化 PID 文件（A11）+ 广播 Running。
        var runtime = new ServiceRuntimeEntry
        {
            Flag = flag, Version = version, Pid = pid,
            State = ServiceRunState.Running, StartedAt = DateTimeOffset.UtcNow,
            InstallPath = entry.ExtractDir,
            // 端口登记（P4 结转 A11）：档案声明端口随运行态登记/持久化，对账检测被抢。
            Ports = section.Ports ?? Array.Empty<int>(),
        };
        _runtime[flag] = runtime;
        await _runtimeStore.SaveAsync(runtime, ct).ConfigureAwait(false);

        // shim 指向当前版本 bin（P4 结转 A4/I5）：启动/切换后覆写，`php -v` 语义随之生效。
        // 决策：shim 失败降级不影响启动（CLI 可用性非服务运行前置）。
        if (_shimsDir is not null)
        {
            try { ServiceShim.Write(_shimsDir, flag.Name, binPath); }
            catch (Exception ex) { _logger.Warning(ex, "shim 写入失败 {Flag}", flag.Name); }
        }

        await PublishStateAsync(flag, ServiceRunState.Running).ConfigureAwait(false);
        _logger.Information("服务已启动 {Flag} v{Version} pid={Pid}", flag.Name, version, pid);

        // 6. 运行中退出监视（FUNC-01）：登记后监视根进程退出，自然退出/崩溃时
        //    自动收尸（按 pid 精确移除登记 + 删 PID 文件 + 广播 Crashed），
        //    保证 UI 状态与真实进程强一致。手动停止先移除登记 → 监视醒来发现无登记即退出。
        _ = MonitorExitAsync(flag, pid).ConfigureAwait(false);
        return OperationResult.Ok();
    }

    /// <inheritdoc />
    public async Task<OperationResult> RestartAsync(ModuleFlag flag, string version, OperationSource source, CancellationToken ct)
    {
        // 重启 = Stop（若在跑）+ Start；非幂等，任一步失败即返回（不重试）。
        if (_runtime.ContainsKey(flag))
        {
            var stop = await StopAsync(flag, source, ct).ConfigureAwait(false);
            if (!stop.Succeeded)
                return stop;
        }
        return await StartAsync(flag, version, source, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OperationResult> SwitchVersionAsync(ModuleFlag flag, string newVersion, OperationSource source, CancellationToken ct)
    {
        // 版本切换（A4）：Stop 当前运行版本 → Start 目标版本。
        // 决策：不回滚——任一步失败即返回真实状态，由用户决策（验收清单 4 要求"可回滚"指能力非自动）。
        var oldVersion = _runtime.TryGetValue(flag, out var runtime) ? runtime.Version : null;

        if (oldVersion is not null)
        {
            _logger.Information("版本切换 {Flag}: {Old} → {New}", flag.Name, oldVersion, newVersion);
            var stop = await StopAsync(flag, source, ct).ConfigureAwait(false);
            if (!stop.Succeeded)
                return Fail("app.service.switchFailed", ApplicationStrings.ServiceStartFailed,
                    flag.Name, "停止旧版本失败：" + stop.Error!.Message);
        }
        else
        {
            _logger.Information("版本切换 {Flag}: (未运行) → {New}", flag.Name, newVersion);
        }

        var start = await StartAsync(flag, newVersion, source, ct).ConfigureAwait(false);
        if (!start.Succeeded && oldVersion is not null)
        {
            // 启动失败且原本在跑：上报含旧版本信息，供用户决策是否回滚。
            _logger.Warning("版本切换失败 {Flag}→{New}，旧版本 {Old} 已停止", flag.Name, newVersion, oldVersion);
        }
        return start;
    }

    // 单飞键：service:{flag}，与 KeyedLock 约定一致（按模块串行化启停）。
    private static string ServiceKey(ModuleFlag flag) => "service:" + flag.Name;

    // 查询依赖模块"装了哪个版本"（Requires 用）：取已安装条目里版本最高的一个。
    // 依赖不是用户选定的版本，所以不存在"切版本"语义，取最新即可。
    private async Task<PackageIndexEntry?> ResolveLatestInstalledAsync(ModuleFlag flag, CancellationToken ct)
    {
        var entries = await _store.ListAsync(flag, ct).ConfigureAwait(false);
        PackageIndexEntry? latest = null;
        var latestVersion = new Version(0, 0);
        foreach (var e in entries)
        {
            if (e.State != PackageState.Installed)
                continue;
            // 版本串可能不是标准四段（如 28.5.0.10 之外的 "1.2.3-beta"）：解析失败按 0 处理，
            // 保持"第一个已安装条目"也能被选中，而不是因为解析失败一个都选不到。
            _ = Version.TryParse(e.Identity.Version, out var parsed);
            if (latest is null || parsed > latestVersion)
            {
                latest = e;
                latestVersion = parsed ?? new Version(0, 0);
            }
        }
        return latest;
    }

    // 查询已安装包：按 flag 过滤，再按 version 匹配（OrdinalIgnoreCase）。
    private async Task<PackageIndexEntry?> ResolveInstalledAsync(ModuleFlag flag, string version, CancellationToken ct)
    {
        var entries = await _store.ListAsync(flag, ct).ConfigureAwait(false);
        foreach (var e in entries)
        {
            if (e.State != PackageState.Installed)
                continue;
            if (string.Equals(e.Identity.Version, version, StringComparison.OrdinalIgnoreCase))
                return e;
        }
        return null;
    }

    // 广播服务状态变更（复用 EventBus，Version 单调递增供消费方去重，C7）。
    private async Task PublishStateAsync(ModuleFlag flag, ServiceRunState state)
    {
        var version = (ulong)Interlocked.Increment(ref _eventVersion);
        await _events.PublishAsync(new ServiceStatusChanged
        {
            Flag = flag, State = state, Version = version,
        }, CancellationToken.None).ConfigureAwait(false);
    }

    // 构造失败结果（错误码 + i18n 消息 + 详情）。
    private static OperationResult Fail(string code, string format, params object[] args)
    {
        return OperationResult.Fail(new ErrorEnvelope
        {
            Code = new ErrorCode(code),
            Message = string.Format(CultureInfo.CurrentCulture, format, args),
        });
    }

    // 把 stderr 尾巴整理成一行可直接进错误消息的文本。
    // 为什么要压成一行：这条消息会经 CLI/UI 单行展示，换行会被折叠或截断在半句话上；
    // 为什么取后半段：子进程的致命原因是最后打出来的那几行，前半段通常只是启动横幅。
    private const int StderrTailMessageLimit = 600;

    private static string DescribeStderrTail(BoundedTextTail tail)
    {
        var raw = tail.Read();
        if (string.IsNullOrWhiteSpace(raw))
            return ApplicationStrings.ServiceNoChildOutput;

        var lines = raw
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static line => line.Length > 0);
        var text = string.Join(" | ", lines);
        return text.Length <= StderrTailMessageLimit
            ? text
            : "…" + text[^StderrTailMessageLimit..];
    }
}
