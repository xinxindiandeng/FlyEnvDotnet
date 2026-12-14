using System.IO;
using System.Text.Json;
using FlyEnv.Application.Environment;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Modules.Contributions;
using FlyEnv.Modules.Generated;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 全模块全链路矩阵（数据驱动）：对商店里**每一个服务模块**跑一遍
/// 「已安装 → 启动 → 运行态/PID 持久化 → 停止 → 清理干净」。
/// </summary>
/// <remarks>
/// 为什么需要它：模块级生命周期此前只有 nginx / php / mysql 三个代表（见
/// <see cref="LifecycleCoordinatorTests"/>），其余几十个模块只有元数据契约
/// （PlatformProfile.json 字段对不对），没有任何一条用例走完整个生命周期。
/// 新增模块（erlang / rabbitmq / rustfs / qdrant …）的档案写错了 binLayout、
/// startCommand、stopCommand，要到真链路 E2E（每周一次、只覆盖每类代表）才会暴露。
/// <para>
/// 档案驱动：用例参数直接读 <c>src/FlyEnv.Modules/*&#47;PlatformProfile.json</c>，
/// 新增模块自动进矩阵——不需要人工往测试里加一行（少一条也不会静默，见
/// <see cref="Matrix_CoversEveryServiceProfile"/>）。
/// </para>
/// <para>
/// 「全链路」的边界：从**已安装**开始。安装/解压/校验由 DownloadFlowTests /
/// AppStoreFlowTests 覆盖；本矩阵验证的是安装之后产品真正要负责的那段——
/// 入口定位、依赖环境注入、PID 持久化、启停报文、停止路径选择。
/// 用 Stub 执行器（不起真进程），所以能在每次 PR 的 ci.yml 上跑。
/// </para>
/// </remarks>
public sealed class AllModuleLifecycleTests
{
    /// <summary>服务型模块标识：以生成注册表的 IsService 为唯一事实源，不再按分类猜测。</summary>
    private static readonly HashSet<string> ServiceFlags = ModuleCatalogGenerated.GeneratedModules()
        .Where(d => d.IsService)
        .Select(d => d.Flag.Name)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>矩阵统一使用的版本号（Stub 执行器不解析版本，只要求与登记一致）。</summary>
    private const string Version = "1.0.0";

    /// <summary>档案摘要：模块目录名 / 模块标识 / 分类。</summary>
    private sealed record ProfileEntry(string Dir, string App, string Category);

    /// <summary>
    /// 矩阵参数：每个服务模块一行（模块目录名 + 模块标识）。
    /// </summary>
    /// <returns>xunit 数据行。</returns>
    public static IEnumerable<object[]> ServiceModules()
        => Profiles()
            .Where(p => ServiceFlags.Contains(p.App))
            .Select(p => new object[] { p.Dir, p.App });

    /// <summary>
    /// 全链路：启动前入口真实存在 → 启动成功并登记 → PID 文件落盘 → 停止成功且清理。
    /// </summary>
    /// <param name="profileDir">模块档案目录名（src/FlyEnv.Modules 下的目录）。</param>
    /// <param name="app">模块标识（档案 module.app，与 ModuleFlag 一致）。</param>
    [Theory(DisplayName = "全模块全链路：安装 → 启动 → 运行态 → 停止")]
    [MemberData(nameof(ServiceModules))]
    public async Task Lifecycle_EveryServiceModule_StartsAndStops(string profileDir, string app)
    {
        var json = ProfileJson(profileDir);
        // 停止路径的期望值从**档案原文**取，而不是问产品自己的解析器——
        // 让被测对象自证等于没测：解析器错了，期望值会跟着一起错。
        var section = CurrentPlatformSection(json);
        section.HasValue.Should().BeTrue($"{app} 缺少 {PlatformName()} 平台节，契约测试本该拦住在编译期");
        var sec = section.GetValueOrDefault();

        var fx = await LifecycleCoordinatorTests.TestFixture.BuildAsync(
            extraProfiles: [(profileDir, json)]);
        try
        {
            await fx.RegisterInstalledAsync(app, Version);
            var flag = new ModuleFlag(app);
            var extractDir = Path.Combine(fx.Root, "modules", app, Version);

            // ---- 1. 启动 ----
            var start = await fx.Coordinator.StartAsync(flag, Version, OperationSource.User, CancellationToken.None);
            start.Succeeded.Should().BeTrue($"{app} 启动失败：{start.Error?.Message}");
            fx.Executor.SpawnCount.Should().Be(1);

            var spawn = fx.Executor.LastSpawnRequest;
            spawn.Should().NotBeNull($"{app} 启动必须拉起进程（SpawnTree）");
            File.Exists(spawn!.FileName).Should().BeTrue(
                $"{app} 的启动入口必须是真实存在的文件（binLayout/startCommand 渲染结果）：{spawn.FileName}");
            spawn.WorkingDirectory.Should().Be(extractDir, $"{app} 应以安装根为工作目录启动");
            spawn.Arguments.Should().NotContain(a => a.Contains("{root}", StringComparison.Ordinal),
                $"{app} 的启动参数必须渲染完 {{root}}，不能把占位符交给子进程");
            // 环境注入的通用不变量：任何值都不该残留 {root}；CLASSPATH 一律显式置空
            // （宿主遗留的旧 JDK classpath 会让 Elasticsearch 在 JarHell 阶段崩）。
            spawn.Environment.Values.Should().NotContain(v => v.Contains("{root}", StringComparison.Ordinal),
                $"{app} 注入的环境变量必须渲染完 {{root}}");
            spawn.Environment.Should().ContainKey("CLASSPATH", $"{app} 必须屏蔽宿主遗留的 CLASSPATH");

            // ---- 1b. 环境贡献：模块声明要注入的 PATH 段与私有变量，必须真的到达子进程 ----
            // 期望值取数据面（ModuleEnvironmentContributions），不调 EnvRenderer——那是被测逻辑。
            var contribution = ModuleEnvironmentContributions.All
                .FirstOrDefault(c => string.Equals(c.Flag.Name, app, StringComparison.OrdinalIgnoreCase));
            if (contribution is not null)
            {
                var pathParts = spawn.Environment[EnvRenderer.PathKey]
                    .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    .ToArray();
                foreach (var segment in contribution.PathSegments)
                {
                    var expected = Path.Combine(extractDir, segment.BinRelPath)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    pathParts.Should().Contain(p => p.Equals(expected, StringComparison.OrdinalIgnoreCase),
                        $"{app} 的 PATH 必须包含贡献声明的目录 {segment.BinRelPath}");
                }

                foreach (var (key, raw) in contribution.Variables)
                {
                    spawn.Environment.Should().ContainKey(key, $"{app} 必须把 {key} 注入子进程");
                    if (raw.Contains("{root}", StringComparison.Ordinal))
                    {
                        spawn.Environment[key].Should().Contain(extractDir,
                            $"{app} 的 {key} 必须渲染到本次安装根");
                    }
                }
            }

            // ---- 2. 运行态 + PID 持久化 ----
            var runtime = fx.Coordinator.GetRuntimeState(flag);
            runtime.Should().NotBeNull($"{app} 启动成功却没有运行态登记");
            runtime!.State.Should().Be(ServiceRunState.Running);
            runtime.Version.Should().Be(Version);
            runtime.InstallPath.Should().Be(extractDir);

            var pidFile = Path.Combine(fx.Root, "runtime", flag.Name + ".json");
            File.Exists(pidFile).Should().BeTrue($"{app} 启动后必须持久化 PID 文件（重启后可对账）");

            // ---- 2b. 端口登记：档案声明了什么，运行态就必须登记什么 ----
            // 对账靠 runtime.Ports 发现"进程已死但端口仍被占"，漏登记等于这条告警永不触发。
            var declaredPorts = sec.TryGetProperty("ports", out var portsEl) && portsEl.ValueKind == JsonValueKind.Array
                ? portsEl.EnumerateArray()
                    .Where(p => p.ValueKind == JsonValueKind.Number)
                    .Select(p => p.GetInt32())
                    .ToArray()
                : Array.Empty<int>();
            runtime.Ports.Should().BeEquivalentTo(declaredPorts,
                $"{app} 的运行态必须原样登记档案声明的端口");

            // ---- 2c. shim：CLI 按模块名调用的入口，必须指向本次安装 ----
            var shimPath = ServiceShim.PathOf(fx.ShimsDir, flag.Name);
            File.Exists(shimPath).Should().BeTrue($"{app} 启动后必须生成 shim（CLI 按模块名调用）");
            (await File.ReadAllTextAsync(shimPath)).Should().Contain(extractDir,
                $"{app} 的 shim 必须指向本次安装目录，而不是别的版本");

            // ---- 3. 停止：graceful（档案声明了 StopCommand）或树杀，二选一 ----
            var stopMode = sec.TryGetProperty("stopMode", out var modeEl) ? modeEl.GetString() : null;
            var stopCommand = sec.TryGetProperty("stopCommand", out var cmdEl) ? cmdEl.GetString() : null;
            var graceful = string.Equals(stopMode, "graceful", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(stopCommand);

            var stop = await fx.Coordinator.StopAsync(flag, OperationSource.User, CancellationToken.None);
            stop.Succeeded.Should().BeTrue($"{app} 停止失败：{stop.Error?.Message}");
            fx.Coordinator.GetRuntimeState(flag).Should().BeNull($"{app} 停止后必须移除运行态登记");
            File.Exists(pidFile).Should().BeFalse($"{app} 停止后必须删除 PID 文件");

            (fx.Executor.RunCount + fx.Executor.KillCount).Should().Be(1,
                $"{app} 停止只能走 graceful 或树杀其中一条路径（不得两条都跑）");

            if (graceful)
            {
                fx.Executor.RunCount.Should().Be(1, $"{app} 声明了 graceful StopCommand，应优先精确停止");
                var run = fx.Executor.LastRunRequest;
                run.Should().NotBeNull($"{app} graceful 停止必须走 RunAsync");
                run!.FileName.Should().NotContain("{root}", $"{app} 的 StopCommand 路径必须渲染");
                run.Arguments.Should().NotContain(a => a.Contains("{root}", StringComparison.Ordinal),
                    $"{app} 的 StopArguments 必须渲染 {{root}}（MySQL 的 --defaults-file 就栽在这里）");
                run.WorkingDirectory.Should().Be(extractDir);
            }
            else
            {
                fx.Executor.KillCount.Should().Be(1, $"{app} 未声明 graceful 停止命令，应直接树杀");
            }
        }
        finally
        {
            await fx.DisposeAsync();
        }
    }

    /// <summary>
    /// 矩阵完整性门禁：档案扫描结果必须全部进矩阵，且不能悄悄变成空集。
    /// </summary>
    /// <remarks>
    /// 数据驱动的最大退化是「一条都不跑」——xunit 对空 MemberData 不报错，整轮依然绿。
    /// 所以这里从两侧对账：生成注册表里 IsService=true 的模块，档案侧与矩阵侧都应有同名行。
    /// </remarks>
    [Fact(DisplayName = "启动矩阵覆盖每个服务模块（空数据不算绿）")]
    public void Matrix_CoversEveryServiceProfile()
    {
        var all = Profiles();
        all.Should().NotBeEmpty("一个档案都没读到说明仓库根找错了——那时 Theory 一条都不跑，却仍显示绿色");

        ServiceFlags.Should().NotBeEmpty("生成注册表里没有服务模块说明源码生成异常——矩阵必须是有效集合");
        var profiled = all.Select(p => p.App).ToHashSet(StringComparer.Ordinal);
        ServiceFlags.Should().BeSubsetOf(profiled, "每个服务模块都必须有 PlatformProfile.json，否则档案驱动矩阵扫不到它");
        var rows = ServiceModules().ToList();
        var actual = rows.Select(row => (string)row[1]).ToHashSet(StringComparer.Ordinal);

        rows.Should().HaveCount(ServiceFlags.Count, "矩阵数据行不得重复或遗漏（重复会让 xUnit 静默跳过重复用例）");
        actual.Should().BeEquivalentTo(ServiceFlags, "每个 IsService=true 模块都必须进全链路矩阵，少一条不许静默");
        actual.Should().NotContain("git", "Console 工具没有常驻进程，不该进服务启动矩阵");
        actual.Should().NotContain("node", "工具型运行时没有常驻服务生命周期，不该进服务启动矩阵");
    }

    /// <summary>读某个模块的档案原文（供同族测试复用档案驱动矩阵）。</summary>
    /// <param name="dir">模块目录名。</param>
    /// <returns>JSON 文本。</returns>
    public static string ProfileJson(string dir)
        => File.ReadAllText(Path.Combine(RepoRoot(), "src", "FlyEnv.Modules", dir, "PlatformProfile.json"));

    /// <summary>取当前平台的档案节（win / macos / linux），键不存在返回 null。</summary>
    /// <param name="json">档案原文。</param>
    /// <returns>平台节元素（已 Clone，脱离文档生命周期）。</returns>
    private static JsonElement? CurrentPlatformSection(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("platforms", out var platforms)
            && platforms.TryGetProperty(PlatformName(), out var section)
                ? section.Clone()
                : null;
    }

    /// <summary>当前平台对应的档案节键。</summary>
    /// <returns>win / macos / linux。</returns>
    private static string PlatformName()
        => OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    /// <summary>扫描仓库里的全部模块档案。</summary>
    /// <returns>按模块标识排序的档案摘要。</returns>
    private static IReadOnlyList<ProfileEntry> Profiles()
    {
        var modulesRoot = Path.Combine(RepoRoot(), "src", "FlyEnv.Modules");
        var list = new List<ProfileEntry>();

        // 只看模块源码目录，避免把 bin/obj 下随构建复制的档案也算进来（会产生重复数据行）。
        foreach (var dir in Directory.EnumerateDirectories(modulesRoot))
        {
            var file = Path.Combine(dir, "PlatformProfile.json");
            if (!File.Exists(file))
                continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("module", out var module))
                continue;
            var app = module.TryGetProperty("app", out var appEl) ? appEl.GetString() : null;
            var category = module.TryGetProperty("category", out var catEl) ? catEl.GetString() : null;
            if (string.IsNullOrEmpty(app) || string.IsNullOrEmpty(category))
                continue;

            list.Add(new ProfileEntry(Path.GetFileName(dir), app, category));
        }

        list.Sort((a, b) => string.CompareOrdinal(a.App, b.App));
        return list;
    }

    /// <summary>从测试程序集所在目录向上找仓库根（以 <c>FlyEnv.slnx</c> 为标记）。</summary>
    /// <returns>仓库根绝对路径。</returns>
    /// <remarks>
    /// 不用相对路径：`dotnet test` 的工作目录由调用方决定，而 <see cref="AppContext.BaseDirectory"/>
    /// 永远是测试程序集所在的 bin 目录，从它向上走是唯一稳定的定位方式。
    /// </remarks>
    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FlyEnv.slnx")))
            directory = directory.Parent;

        if (directory is null)
            throw new InvalidOperationException(
                $"从 {AppContext.BaseDirectory} 向上找不到 FlyEnv.slnx，无法定位仓库根——全模块矩阵无法执行");

        return directory.FullName;
    }
}
