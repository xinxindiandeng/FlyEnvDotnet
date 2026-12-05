using System.Collections;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;

namespace FlyEnv.FlowTests;

/// <summary>
/// 全流程④：虚拟环境与系统环境隔离（不污染宿主、不影响系统里已有的服务）。
///
/// 隔离的判据不是"我们没打算改系统环境"，而是**可观测的三条事实**：
/// ① 注入的环境变量只出现在子进程里（子进程自己落盘自证），宿主进程读不到；
/// ② 宿主进程的环境变量集合在启停前后完全一致（没有偷偷 SetEnvironmentVariable）；
/// ③ 所有落盘产物（模块、shim、下载、日志）都在运行目录内，没有写到系统目录。
/// </summary>
public class IsolationFlowTests
{
    private static readonly ModuleFlag Iso = new("hbiso");
    private const string Version = "1.0.0";
    private const string Marker = "isolated-marker-7f3a";

    [Fact(DisplayName = "环境隔离：注入只进子进程；宿主环境变量集合启停前后完全一致")]
    public async Task EnvIsolation_InjectsIntoChildOnly_HostEnvUnchanged()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Iso, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(Version));
        fx.RegisterVersion(Iso, Version, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Iso, Version, null, CancellationToken.None)).Succeeded.Should().BeTrue();

        var extractDir = fx.ExtractDir(Iso, Version);
        Directory.CreateDirectory(Path.Combine(extractDir, "bin"));

        // 声明：PATH 前置 <root>/bin，并注入私有变量。
        fx.EnvContributions.Register(
        [
            new EnvironmentContributionData
            {
                Flag = Iso,
                PathSegments = [new PathSegment { BinRelPath = "bin", Priority = 0 }],
                Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["HB_MARKER"] = Marker,
                },
            },
        ]);

        // 宿主基线：全部环境变量（键+值），用于前后对比。
        var hostBefore = SnapshotHostEnv();
        Environment.GetEnvironmentVariable("HB_MARKER").Should().BeNull("宿主进程本来不该有这个变量");

        (await fx.StartAsync(Iso, Version, CancellationToken.None)).Succeeded.Should().BeTrue();

        // ---- ① 子进程确实收到了注入（由子进程自己落盘，不是我们替它声明）----
        var envDump = Path.Combine(extractDir, "env.txt");
        (await FlowWorkspace.WaitUntilAsync(() => File.Exists(envDump))).Should().BeTrue();
        var lines = await File.ReadAllLinesAsync(envDump);
        lines.Should().Contain("HB_MARKER=" + Marker, "私有变量必须注入到子进程");

        var pathHead = lines.First(l => l.StartsWith("PATH_HEAD=", StringComparison.Ordinal))["PATH_HEAD=".Length..];
        var firstSegment = pathHead.Split('|')[0];
        firstSegment.Should().Be(Path.Combine(extractDir, "bin"),
            "模块 bin 目录必须排在子进程 PATH 最前面");

        // ---- ② 宿主进程环境没被改动（逐键逐值比对）----
        var hostAfter = SnapshotHostEnv();
        hostAfter.Should().BeEquivalentTo(hostBefore, "启停服务不应修改宿主进程的环境变量");
        Environment.GetEnvironmentVariable("HB_MARKER").Should().BeNull("注入变量不能泄漏进宿主进程");

        // ---- ③ shim 只落在运行目录的 shims/ 下，且不在宿主 PATH 上 ----
        var shimPath = ServiceShim.PathOf(fx.ShimsDir, Iso.Name);
        File.Exists(shimPath).Should().BeTrue("启动后应生成 shim，供 CLI 按模块名调用");
        Path.GetFullPath(shimPath).Should().StartWith(Path.GetFullPath(fx.Root),
            "shim 必须落在运行目录内，不能写到系统 PATH 目录");
        var shimText = await File.ReadAllTextAsync(shimPath);
        shimText.Should().Contain(Path.Combine(extractDir, Path.GetFileName(FlowWorkspace.FixtureBinaryPath)),
            "shim 必须指向本次启用的版本（安装目录内的可执行文件）");

        var hostPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        hostPath.Split(Path.PathSeparator)
            .Should().NotContain(fx.ShimsDir, "运行目录的 shims 不得混进宿主 PATH");

        // ---- 停止后仍然隔离：宿主环境不变、模块产物仍在运行目录内 ----
        (await fx.Lifecycle.StopAsync(Iso, OperationSource.User, CancellationToken.None)).Succeeded.Should().BeTrue();
        SnapshotHostEnv().Should().BeEquivalentTo(hostBefore, "停止服务同样不应改动宿主环境");

        Directory.Exists(extractDir).Should().BeTrue();
        Path.GetFullPath(extractDir).Should().StartWith(Path.GetFullPath(fx.Root),
            "模块解压目录必须在运行目录内（不写系统目录）");
    }

    [Fact(DisplayName = "环境隔离：同一模块重复启动不重复叠加 PATH 段（幂等）")]
    public async Task EnvIsolation_RepeatedStart_DoesNotDuplicatePathSegments()
    {
        await using var fx = new FlowWorkspace();
        var port = FlowWorkspace.FreePort();
        fx.WriteProfile(Iso, port);
        await fx.LoadProfilesAsync(CancellationToken.None);

        await using var server = new MiniHttpServer(FlowWorkspace.BuildFixtureZip(Version));
        fx.RegisterVersion(Iso, Version, server.Url("/hb-1.0.0.zip"));
        (await fx.InstallAsync(Iso, Version, null, CancellationToken.None)).Succeeded.Should().BeTrue();

        var extractDir = fx.ExtractDir(Iso, Version);
        Directory.CreateDirectory(Path.Combine(extractDir, "bin"));
        fx.EnvContributions.Register(
        [
            new EnvironmentContributionData
            {
                Flag = Iso,
                PathSegments = [new PathSegment { BinRelPath = "bin", Priority = 0 }],
            },
        ]);

        (await fx.StartAsync(Iso, Version, CancellationToken.None)).Succeeded.Should().BeTrue();
        var first = await File.ReadAllLinesAsync(Path.Combine(extractDir, "env.txt"));

        // 重启一次，再读子进程看到的环境：PATH 里那一段不能出现两次。
        (await fx.Lifecycle.RestartAsync(Iso, Version, OperationSource.User, CancellationToken.None))
            .Succeeded.Should().BeTrue();
        (await FlowWorkspace.WaitUntilAsync(() => File.ReadAllLines(Path.Combine(extractDir, "env.txt"))
                .Any(l => l.StartsWith("PATH_HEAD=", StringComparison.Ordinal))))
            .Should().BeTrue();

        var second = await File.ReadAllLinesAsync(Path.Combine(extractDir, "env.txt"));
        var head = second.First(l => l.StartsWith("PATH_HEAD=", StringComparison.Ordinal));
        var segments = head["PATH_HEAD=".Length..].Split('|', StringSplitOptions.RemoveEmptyEntries);
        // 前两段里该目录只出现一次（重复叠加会让 PATH 越用越长）。
        segments.Count(s => s == Path.Combine(extractDir, "bin")).Should().BeLessThanOrEqualTo(1);
        first.Should().NotBeEmpty();
    }

    // 宿主进程全部环境变量（键+值）的快照，用于"启停前后完全一致"的比对。
    private static Dictionary<string, string> SnapshotHostEnv()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = entry.Key?.ToString() ?? string.Empty;
            dict[key] = entry.Value?.ToString() ?? string.Empty;
        }
        return dict;
    }
}
