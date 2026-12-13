using System.IO;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 全模块「全链路尾巴」矩阵：在 <see cref="AllModuleLifecycleTests"/>（安装→启动→停止）之上，
/// 补两段每个服务都必须走通、但通用链路容易漏掉的收尾动作：
/// 重启（停完还能再起）与卸载（停完删干净、删完不可再起）。
/// </summary>
/// <remarks>
/// 为什么这两段值钱：
/// <list type="bullet">
/// <item>重启：真实事故是"第二次启动被 alreadyRunning 或残留 PID 文件挡住"——
/// 状态机/go 文件/运行态登记只要有一处没清，UI 上就表现为"服务再也起不来"，
/// 而单次启停用例永远看不到。</item>
/// <item>卸载：早版本的卸载只删索引不删目录（ModuleInstallProbe 仍判已安装），
/// 且删完还能被启动。这两条断言分别钉住"真删"和"删后不可用"。</item>
/// </list>
/// 数据行直接复用 <see cref="AllModuleLifecycleTests.ServiceModules"/>（同一份档案扫描），
/// 不另维护一份模块清单——新增模块自动进矩阵，也不会出现两张表对不上。
/// </remarks>
public sealed class AllModuleLifecycleChainTests
{
    /// <summary>矩阵统一版本号（与 AllModuleLifecycleTests 保持一致）。</summary>
    private const string Version = "1.0.0";

    /// <summary>
    /// 重启链路：启动 → 停止 → 再启动 → 再停止，两次都必须干净成功。
    /// </summary>
    /// <param name="profileDir">模块档案目录名。</param>
    /// <param name="app">模块标识。</param>
    [Theory(DisplayName = "全模块全链路：停止后可重启，运行态与 PID 文件可重入")]
    [MemberData(nameof(AllModuleLifecycleTests.ServiceModules), MemberType = typeof(AllModuleLifecycleTests))]
    public async Task Restart_EveryServiceModule_ReentersRunning(string profileDir, string app)
    {
        var fx = await LifecycleCoordinatorTests.TestFixture.BuildAsync(
            extraProfiles: [(profileDir, AllModuleLifecycleTests.ProfileJson(profileDir))]);
        try
        {
            await fx.RegisterInstalledAsync(app, Version);
            var flag = new ModuleFlag(app);
            var pidFile = Path.Combine(fx.Root, "runtime", flag.Name + ".json");

            var first = await fx.Coordinator.StartAsync(flag, Version, OperationSource.User, CancellationToken.None);
            first.Succeeded.Should().BeTrue($"{app} 首次启动失败：{first.Error?.Message}");
            File.Exists(pidFile).Should().BeTrue($"{app} 首次启动后 PID 文件必须落盘");

            var stop = await fx.Coordinator.StopAsync(flag, OperationSource.User, CancellationToken.None);
            stop.Succeeded.Should().BeTrue($"{app} 停止失败：{stop.Error?.Message}");
            File.Exists(pidFile).Should().BeFalse($"{app} 停止后 PID 文件必须删除，否则重启对账会误判");

            // 重入：真实事故是第二次启动被"已在运行"（运行态没清）或残留 PID 文件挡住。
            var second = await fx.Coordinator.StartAsync(flag, Version, OperationSource.User, CancellationToken.None);
            second.Succeeded.Should().BeTrue(
                $"{app} 停止后无法再次启动（残留运行态或状态机没回 Running）：{second.Error?.Message}");
            fx.Executor.SpawnCount.Should().Be(2, $"{app} 两次启动应各拉起一次进程，不得复用旧进程");
            fx.Coordinator.GetRuntimeState(flag)!.State.Should().Be(ServiceRunState.Running);
            File.Exists(pidFile).Should().BeTrue($"{app} 重启后 PID 文件必须重新落盘");

            var finalStop = await fx.Coordinator.StopAsync(flag, OperationSource.User, CancellationToken.None);
            finalStop.Succeeded.Should().BeTrue($"{app} 第二次停止失败：{finalStop.Error?.Message}");
            fx.Coordinator.GetRuntimeState(flag).Should().BeNull($"{app} 第二次停止后仍残留运行态");
            (fx.Executor.RunCount + fx.Executor.KillCount).Should().Be(
                2, $"{app} 两次停止应各走一条路径（graceful 或树杀），不得合并或跳过");
        }
        finally
        {
            await fx.DisposeAsync();
        }
    }

    /// <summary>
    /// 卸载链路：启动 → 停止 → 卸载 → 目录/索引/PID 全清 → 不可再启动。
    /// </summary>
    /// <param name="profileDir">模块档案目录名。</param>
    /// <param name="app">模块标识。</param>
    [Theory(DisplayName = "全模块全链路：停止后卸载，目录/索引/PID 清理且不可再启")]
    [MemberData(nameof(AllModuleLifecycleTests.ServiceModules), MemberType = typeof(AllModuleLifecycleTests))]
    public async Task Uninstall_EveryServiceModule_RemovesAllTraces(string profileDir, string app)
    {
        var fx = await LifecycleCoordinatorTests.TestFixture.BuildAsync(
            extraProfiles: [(profileDir, AllModuleLifecycleTests.ProfileJson(profileDir))]);
        try
        {
            await fx.RegisterInstalledAsync(app, Version);
            var flag = new ModuleFlag(app);
            var extractDir = Path.Combine(fx.Root, "modules", app, Version);
            var pidFile = Path.Combine(fx.Root, "runtime", flag.Name + ".json");

            // 卸载前必须真的跑过一遍：只删空目录的话，测不到"运行中的服务被卸载"这个真实入口。
            var start = await fx.Coordinator.StartAsync(flag, Version, OperationSource.User, CancellationToken.None);
            start.Succeeded.Should().BeTrue($"{app} 卸载前置启动失败：{start.Error?.Message}");
            var stop = await fx.Coordinator.StopAsync(flag, OperationSource.User, CancellationToken.None);
            stop.Succeeded.Should().BeTrue($"{app} 卸载前置停止失败：{stop.Error?.Message}");

            var entries = await fx.Composition.Manager.ListAsync(flag, CancellationToken.None);
            entries.Should().ContainSingle($"{app} 启动前应恰好登记一条安装记录");
            var uninstall = await fx.Composition.Manager.UninstallAsync(entries[0].Identity, CancellationToken.None);
            uninstall.Succeeded.Should().BeTrue($"{app} 卸载失败：{uninstall.Error?.Message}");

            Directory.Exists(extractDir).Should().BeFalse($"{app} 卸载必须真的删除解压目录（假卸载会留着占盘）");
            (await fx.Composition.Manager.ListAsync(flag, CancellationToken.None))
                .Should().BeEmpty($"{app} 卸载必须移走索引，否则模块页仍显示已安装");
            File.Exists(pidFile).Should().BeFalse($"{app} 卸载后不得残留 PID 文件");

            // 删索引之后包→服务联动必须拒绝，而不是拿空目录再拉起一次进程。
            var afterUninstall = await fx.Coordinator.StartAsync(
                flag, Version, OperationSource.User, CancellationToken.None);
            afterUninstall.Succeeded.Should().BeFalse($"{app} 卸载后仍能启动，说明包→服务联动失效");
            afterUninstall.Error!.Code.Code.Should().Be("app.service.notInstalled");
        }
        finally
        {
            await fx.DisposeAsync();
        }
    }
}
