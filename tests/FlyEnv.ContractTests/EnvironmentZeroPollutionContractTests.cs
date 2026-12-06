using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Modules.Contributions;
using Serilog;

namespace FlyEnv.ContractTests;

/// <summary>
/// 环境零污染契约测试（架构 §8.5 / 开发文档「系统 PATH 零修改」）。
/// 执行"服务环境注入 + shim 版本切换"后，断言系统级环境事实零变化：
/// 1) 当前进程 PATH 未被改写（<see cref="System.Environment.SetEnvironmentVariable"/> 会立即暴露）；
/// 2) Windows HKCU/HKLM 的 Environment 键内容逐字节一致（经 reg.exe 原文摘要，避免引入注册表 NuGet 依赖）；
/// 3) shell profile（bash/zsh/fish/profile、/etc/profile、/etc/environment）的存在性与内容不变。
/// 提供两层用例：单元级（直击环境注入/shim）与全链路（真实 LifecycleCoordinator 启停/版本切换）。
/// 范围说明：hosts 是站点创建时的用户显式操作（自带备份/回滚），HKCU Run 是用户显式开启的开机自启，
/// 二者不属"环境变量污染"，故不纳入本断言。
/// </summary>
[Trait("Category", "Contract")]
public class EnvironmentZeroPollutionContractTests
{
    // 覆盖主流通用 shell 的用户级与系统级 profile；不存在也参与比较（"缺失"本身是不变量）。
    private static readonly string[] ProfileFiles =
    [
        ".bashrc",
        ".bash_profile",
        ".profile",
        ".zshrc",
        ".config/fish/config.fish",
        "/etc/profile",
        "/etc/environment",
    ];

    [Fact(DisplayName = "环境零污染：注入/shim 切换后 PATH、注册表 Environment、shell profile 均不变")]
    public void ServiceOperations_DoNotTouchSystemEnvironment()
    {
        // 快照必须在执行任何被测操作之前采集。
        var before = Snapshot();

        // 全部写入限定在临时沙箱，测试后清理，确保断言只反映被测代码的副作用。
        var sandbox = Path.Combine(Path.GetTempPath(), "flyenv-zero-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1) 服务启动的环境渲染：纯计算 + 只读宿主 PATH，只产出待注入子进程的字典。
            var env = EnvRenderer.Render(
                new EnvironmentContributionData
                {
                    Flag = ModuleFlags.Php,
                    PathSegments = [new PathSegment { BinRelPath = "bin", Priority = 10 }],
                },
                sandbox);
            env[EnvRenderer.PathKey].Should().StartWith(
                Path.Combine(sandbox, "bin"),
                "模块 PATH 段应只前置到子进程环境字典，而非修改宿主环境");

            // 2) 版本切换的真实系统触点：shim 原子覆写；只允许写 sandbox 内文件。
            var shims = Path.Combine(sandbox, "shims");
            ServiceShim.Write(shims, "php", Path.Combine(sandbox, "v1", "php"));
            ServiceShim.Write(shims, "php", Path.Combine(sandbox, "v2", "php"));
            File.Exists(ServiceShim.PathOf(shims, "php")).Should().BeTrue("shim 应写在实际运行目录");
        }
        finally
        {
            TryDelete(sandbox);
        }

        // 记录级结构相等：PATH 字符串、两个注册表摘要、profile 摘要逐项一致。
        var after = Snapshot();
        after.Should().Be(before, "环境注入与版本切换只允许影响子进程/运行目录，系统环境必须零变化");
    }

    /// <summary>
    /// 全链路：真实协调器执行「启动 → 版本切换 → 停止」（Stub 执行器不真起进程），
    /// 断言系统环境零变化，并确认 shim/PID 等副作用全部落在临时运行根目录内。
    /// </summary>
    [Fact(DisplayName = "环境零污染：真实启停/版本切换全链路不触碰系统环境")]
    public async Task LifecycleStartAndSwitch_DoNotTouchSystemEnvironment()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-zero-lc-" + Guid.NewGuid().ToString("N"));
        var logger = LoggingBootstrapper.Configure();
        var backgroundTasks = new BackgroundTaskRegistry();
        var events = new EventBus(logger, backgroundTasks);
        using var composition = PackageComposition.Build(new PathConfiguration(root), events);

        try
        {
            // 平台档案：三平台节均声明，保证 Windows/Linux/macOS 都能解析到启动模板。
            await WriteNginxProfileAsync(root, CancellationToken.None);
            var profiles = new PlatformProfileIndex(Path.Combine(root, "Profiles"));
            await profiles.LoadAsync(CancellationToken.None);

            // 环境贡献：使用真实模块声明（nginx 的 bin 段），确保启动时真的走 PATH 渲染。
            var contributions = new EnvironmentContributionRegistry();
            contributions.Register(ModuleEnvironmentContributions.All);

            var executor = new StubExecutor();
            var shimsDir = Path.Combine(root, "shims");
            var coordinator = new LifecycleCoordinator(
                new KeyedLock(), events, executor, composition.Store, profiles, contributions,
                new RuntimeStore(new PathConfiguration(root)), composition.Platform, logger,
                shimsDir, livenessWindow: TimeSpan.Zero, stopExitWindow: TimeSpan.Zero);

            // 两个版本都登记为已安装，才能完成"停旧启新"的真实切换。
            await RegisterInstalledAsync(composition, root, "1.26.2", CancellationToken.None);
            await RegisterInstalledAsync(composition, root, "1.27.0", CancellationToken.None);

            // 快照必须在任何启停动作之前。
            var before = Snapshot();
            var flag = new ModuleFlag("nginx");

            (await coordinator.StartAsync(flag, "1.26.2", OperationSource.User, CancellationToken.None))
                .Succeeded.Should().BeTrue("预置的已安装包应能启动");
            (await coordinator.SwitchVersionAsync(flag, "1.27.0", OperationSource.User, CancellationToken.None))
                .Succeeded.Should().BeTrue("版本切换应停旧启新");
            (await coordinator.StopAsync(flag, OperationSource.User, CancellationToken.None))
                .Succeeded.Should().BeTrue("停止应成功");

            // 副作用证明：shim 确实写过，但只在临时根目录内。
            File.Exists(ServiceShim.PathOf(shimsDir, "nginx")).Should().BeTrue("版本切换应写入 shim");
            executor.SpawnCount.Should().Be(2, "启动 + 切换各启一次");

            Snapshot().Should().Be(before, "全链路启停/切换只允许影响运行目录，系统环境必须零变化");
        }
        finally
        {
            TryDelete(root);
        }
    }

    /// <summary>写入三平台 nginx 档案（binLayout 用 {root} 占位，由 Stub 执行器避免真起进程）。</summary>
    private static Task WriteNginxProfileAsync(string root, CancellationToken ct)
    {
        var dir = Path.Combine(root, "Profiles", "Nginx");
        Directory.CreateDirectory(dir);
        return File.WriteAllTextAsync(Path.Combine(dir, "PlatformProfile.json"),
            """{"module":{"app":"nginx","category":"WebServer","displayName":"Nginx"},"versionProbe":{"command":"nginx","arguments":["-v"],"regex":"nginx/(\\d+\\.\\d+\\.\\d+)"},"platforms":{"win":{"package":{"app":"nginx"},"binLayout":["{root}/nginx.exe"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/nginx.exe","stopArguments":["-s","quit"],"ports":[80,443]},"linux":{"package":{"app":"nginx","libcVariants":["glibc","musl"]},"binLayout":["{root}/sbin/nginx"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/sbin/nginx","stopArguments":["-s","quit"],"ports":[80,443]},"macos":{"package":{"app":"nginx"},"binLayout":["{root}/sbin/nginx"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/sbin/nginx","stopArguments":["-s","quit"],"ports":[80,443]}}}""",
            ct);
    }

    /// <summary>在包索引中登记一个 Installed 条目（仅目录 + 索引，不下载）。</summary>
    private static Task RegisterInstalledAsync(
        PackageComposition composition, string root, string version, CancellationToken ct)
    {
        var extractDir = Path.Combine(root, "modules", "nginx", version);
        Directory.CreateDirectory(extractDir);

        // 造出档案 binLayout 指向的可执行文件。
        // 启动前会校验它真实存在（见 LifecycleCoordinator 3-pre）——真实的 Installed 条目
        // 一定是解压出了二进制的，只建空目录的夹具不忠实。
        // ⚠ 这条只在 CI 上才会暴露：本地沙箱禁止 reg.exe，本用例在 Snapshot() 阶段就中止了，
        // 根本走不到启动这一步。
        var binPath = OperatingSystem.IsWindows()
            ? Path.Combine(extractDir, "nginx.exe")
            : Path.Combine(extractDir, "sbin", "nginx");
        Directory.CreateDirectory(Path.GetDirectoryName(binPath)!);
        File.WriteAllText(binPath, string.Empty);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(binPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var identity = PackageManager.BuildIdentity(
            new ModuleFlag("nginx"), version, composition.Platform);
        return composition.Store.RegisterAsync(new PackageIndexEntry
        {
            Identity = identity,
            State = PackageState.Installed,
            ExtractDir = extractDir,
            ZipPath = string.Empty,
            Url = string.Empty,
        }, ct);
    }

    /// <summary>采集系统环境三要素快照。</summary>
    private static SystemEnvironmentSnapshot Snapshot()
        => new(
            System.Environment.GetEnvironmentVariable(EnvRenderer.PathKey) ?? string.Empty,
            RegistryDigest(@"HKCU\Environment"),
            RegistryDigest(@"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment"),
            ProfileDigest());

    /// <summary>
    /// 注册表键内容摘要：reg.exe 输出按字节哈希，规避代码页/系统语言差异，
    /// 且覆盖键内全部值（不止 Path），满足"Environment 键零变化"的强断言。
    /// </summary>
    private static string RegistryDigest(string key)
    {
        if (!OperatingSystem.IsWindows())
            return "n/a";

        using var process = Process.Start(new ProcessStartInfo("reg.exe", $"query \"{key}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        using var buffer = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(buffer);
        process.WaitForExit();
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }

    /// <summary>用户级与系统级 profile 合并摘要：文件缺失、空文件与内容变化都会改变结果。</summary>
    private static string ProfileDigest()
    {
        var home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        var sb = new StringBuilder();
        foreach (var relative in ProfileFiles)
        {
            var path = Path.IsPathRooted(relative) ? relative : Path.Combine(home, relative);
            sb.Append(path).Append('=')
              .Append(File.Exists(path)
                  ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
                  : "<missing>")
              .Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>清理沙箱；清理失败不影响断言结论。</summary>
    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
            // 测试产物清理失败可忽略（不在系统目录）。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上：仅临时目录，无污染风险。
        }
    }

    /// <summary>系统环境快照（record 提供逐项结构相等）。</summary>
    private sealed record SystemEnvironmentSnapshot(
        string ProcessPath,
        string UserEnvironment,
        string MachineEnvironment,
        string ShellProfiles);

    /// <summary>
    /// Stub 执行器：记录调用次数但不起真实进程（避免测试污染进程列表/端口），
    /// PID 恒存活以跳过退出收尸，保证断言只关注系统环境是否被改写。
    /// </summary>
    private sealed class StubExecutor : ICommandExecutor
    {
        private int _pid;

        /// <summary>SpawnTreeAsync 调用次数。</summary>
        public int SpawnCount;

        /// <inheritdoc />
        public Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct)
            => Task.FromResult(new CommandResult { ExitCode = 0 });

        /// <inheritdoc />
        public Task<int> SpawnTreeAsync(CommandRequest request, CancellationToken ct)
        {
            SpawnCount++;
            return Task.FromResult(++_pid + 30000);
        }

        /// <inheritdoc />
        public Task KillTreeAsync(int pid, CancellationToken ct) => Task.CompletedTask;

        /// <inheritdoc />
        public bool IsProcessAlive(int pid) => true;

        /// <inheritdoc />
        public Task WaitForExitAsync(int pid, CancellationToken ct)
            => Task.Delay(Timeout.Infinite, ct);

        /// <inheritdoc />
        public IReadOnlyList<ProcessInfo> SearchProcesses(string nameFilter) => [];
    }
}
