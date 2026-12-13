using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Environment;
using FlyEnv.Application.Events;
using FlyEnv.Application.Lifecycle;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Concurrency;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Concurrency;
using FlyEnv.Infrastructure.Execution;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Privileges;
using FlyEnv.Infrastructure.Runtime;
using FlyEnv.Modules.Contributions;
using Serilog;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 生命周期协调器测试（P3 验收清单 1/3/9）。P4 结转用例见 LifecycleP4CarryoverTests.cs（partial 分文件）。
/// 场景：
/// 1. 启动未安装包 → Fail(notInstalled)（验收清单 9 包→服务联动）
/// 2. 启动已安装包 → Ok + 运行态登记 + 广播 Running（验收清单 1）
/// 3. 重复启动 → Fail(alreadyRunning)
/// 4. 停止未运行 → Fail(notRunning)
/// 5. 停止已运行 → Ok + 移除登记 + 广播 Stopped
/// 6. 并发启动 → 单飞（SpawnTree 仅调用 1 次，验收清单 3）
/// </summary>
public partial class LifecycleCoordinatorTests
{
    /// <summary>启动未安装的包 → 失败（包→服务联动，验收清单 9）。</summary>
    [Fact(DisplayName = "启动未安装包 → Fail(notInstalled)")]
    public async Task Start_NotInstalled_ReturnsFail()
    {
        // Given:空索引（无已安装包）
        var fx = await TestFixture.BuildAsync();
        try
        {
            // When:启动未安装的 nginx
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            // Then:失败，错误码 notInstalled
            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.notInstalled");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>启动已安装包 → 成功 + 运行态登记 + 广播 Running（验收清单 1）。</summary>
    [Fact(DisplayName = "启动已安装包 → Ok + 登记 + 广播 Running")]
    public async Task Start_Installed_SucceedsAndBroadcasts()
    {
        // Given:索引中已登记 nginx 1.26.2 Installed
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            // When:启动
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            // Then:成功 + 运行态登记 + 事件 Running
            result.Succeeded.Should().BeTrue();
            fx.Executor.SpawnCount.Should().Be(1);
            var runtime = fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx"));
            runtime.Should().NotBeNull();
            runtime!.Pid.Should().Be(StubCommandExecutor.StubPid);
            runtime.State.Should().Be(ServiceRunState.Running);
            // EventBus 订阅循环异步消费：广播可能滞后于 StartAsync 返回（负载下时序抖动，轮询消抖）。
            await WaitForEventAsync(fx, s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Running);
            fx.Events.OfType<ServiceStatusChanged>().Should().ContainSingle(s =>
                s.Flag.Name == "nginx" && s.State == ServiceRunState.Running);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 轮询等待目标状态事件到达（真实 EventBus 订阅循环异步消费，
    /// 事件可能滞后于协调器操作返回；隔离跑必达、满负载偶滞后——轮询替代裸断言消抖）。
    /// </summary>
    private static async Task WaitForEventAsync(TestFixture fx, Func<ServiceStatusChanged, bool> match, int timeoutMs = 5000)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (System.Environment.TickCount64 < deadline)
        {
            if (fx.Events.OfType<ServiceStatusChanged>().Any(match))
                return;
            await Task.Delay(20);
        }
        // 超时放行：由调用方的断言给出精确失败信息（防双份报错文案）。
    }

    /// <summary>
    /// 等待任意领域事件（ServiceAlerted 等非状态事件）到达。与上面的 WaitForEventAsync 同理：
    /// EventBus 订阅循环异步消费，CI 上断言可能跑在投递前面。
    /// </summary>
    private static async Task WaitForAnyEventAsync(
        TestFixture fx, Func<DomainEvent, bool> match, int timeoutMs = 5000)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (System.Environment.TickCount64 < deadline)
        {
            if (fx.Events.Any(match))
                return;
            await Task.Delay(20);
        }
    }

    /// <summary>重复启动已在运行的服务 → 拒绝（幂等性边界）。</summary>
    [Fact(DisplayName = "重复启动 → Fail(alreadyRunning)")]
    public async Task Start_AlreadyRunning_ReturnsFail()
    {
        // Given:nginx 已启动
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        try
        {
            // When:再次启动
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            // Then:拒绝，SpawnTree 未重复调用
            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.alreadyRunning");
            fx.Executor.SpawnCount.Should().Be(1);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>停止未运行的服务 → 失败。</summary>
    [Fact(DisplayName = "停止未运行 → Fail(notRunning)")]
    public async Task Stop_NotRunning_ReturnsFail()
    {
        var fx = await TestFixture.BuildAsync();
        try
        {
            var result = await fx.Coordinator.StopAsync(
                new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.notRunning");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>停止已运行服务 → graceful admin command 成功 + 移除登记 + 广播 Stopped（验收清单 1）。</summary>
    [Fact(DisplayName = "停止已运行 → graceful admin command + 移除 + 广播 Stopped")]
    public async Task Stop_Running_SucceedsAndBroadcasts()
    {
        // Given:nginx 已启动
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        try
        {
            // When:停止
            var result = await fx.Coordinator.StopAsync(
                new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);

            // Then:成功 + 走 graceful admin command（RunAsync）不走 KillTree + 登记移除 + 事件 Stopped
            result.Succeeded.Should().BeTrue();
            fx.Executor.RunCount.Should().Be(1);
            fx.Executor.KillCount.Should().Be(0);
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();
            // 同上：Stopped 广播异步消费，轮询消抖后再断言。
            await WaitForEventAsync(fx, s => s.Flag.Name == "nginx" && s.State == ServiceRunState.Stopped);
            fx.Events.OfType<ServiceStatusChanged>().Should().Contain(s =>
                s.Flag.Name == "nginx" && s.State == ServiceRunState.Stopped);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>graceful 停止命令的 {root} 占位符被正确渲染为安装根（验收清单 1 精确停止）。</summary>
    [Fact(DisplayName = "graceful 停止命令 → {root} 渲染为安装根")]
    public async Task Stop_Graceful_RendersRootPlaceholder()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        try
        {
            await fx.Coordinator.StopAsync(new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);

            // 断言：StopCommand 的 {root} 被替换为实际安装根，参数为 ["-s","quit"]。
            fx.Executor.LastRunRequest.Should().NotBeNull();
            fx.Executor.LastRunRequest!.FileName.Should().Contain("nginx");
            fx.Executor.LastRunRequest.FileName.Should().NotContain("{root}");
            fx.Executor.LastRunRequest.Arguments.Should().Equal("-s", "quit");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>graceful 停止**参数**里的 {root} 也要渲染（MySQL mysqladmin --defaults-file）。</summary>
    [Fact(DisplayName = "graceful 停止参数 → {root} 渲染为安装根")]
    public async Task Stop_Graceful_RendersRootPlaceholderInArguments()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("mysql", "8.0.46");
        await fx.Coordinator.StartAsync(new ModuleFlag("mysql"), "8.0.46", OperationSource.User, CancellationToken.None);
        try
        {
            await fx.Coordinator.StopAsync(new ModuleFlag("mysql"), OperationSource.User, CancellationToken.None);

            // 断言：退出码为 0（未被当成失败而回退树杀），且参数里没有残留 {root}。
            fx.Executor.KillCount.Should().Be(0);
            fx.Executor.LastRunRequest.Should().NotBeNull();
            fx.Executor.LastRunRequest!.Arguments.Should().NotContain(a => a.Contains("{root}"));
            fx.Executor.LastRunRequest.Arguments.Should().Contain(a => a.Contains(fx.Root));
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>graceful admin command 返回非 0 → 回退 KillTree 树杀（验收清单 1 停止回退）。</summary>
    [Fact(DisplayName = "graceful 停止失败 → 回退 KillTree")]
    public async Task Stop_GracefulFails_FallbackKillTree()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        // 模拟 graceful 停止命令返回失败
        fx.Executor.RunExitCode = 1;
        try
        {
            var result = await fx.Coordinator.StopAsync(
                new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);

            // 断言：先尝试 RunAsync，失败后回退 KillTree，最终成功停止。
            result.Succeeded.Should().BeTrue();
            fx.Executor.RunCount.Should().Be(1);
            fx.Executor.KillCount.Should().Be(1);
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>并发启动同一服务 → 单飞（SpawnTree 仅 1 次，验收清单 3）。</summary>
    [Fact(DisplayName = "并发启动 → 单飞（无双重启动）")]
    public async Task ConcurrentStart_SingleFlight()
    {
        // Given:nginx 已安装
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            // When:并发发起两个 Start
            var t1 = fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
            var t2 = fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.Mcp, CancellationToken.None);
            var results = await Task.WhenAll(t1, t2);

            // Then:恰好一个成功一个 alreadyRunning，SpawnTree 仅 1 次（单飞）
            var okCount = results.Count(r => r.Succeeded);
            okCount.Should().Be(1);
            results.Count(r => !r.Succeeded).Should().Be(1);
            fx.Executor.SpawnCount.Should().Be(1);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>启动服务时注入 PATH 段到子进程环境（I5 环境注入生效，验收清单 5）。</summary>
    [Fact(DisplayName = "启动 → PATH 段注入子进程环境")]
    public async Task Start_InjectsPathSegment()
    {
        // Given:nginx 已安装，环境贡献表声明 nginx 的 bin 段
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            // 断言：SpawnTree 收到的 Environment 含 PATH，且前置了 nginx 的安装根/bin。
            fx.Executor.LastSpawnRequest.Should().NotBeNull();
            fx.Executor.LastSpawnRequest!.Environment.Should().ContainKey("PATH");
            var path = fx.Executor.LastSpawnRequest.Environment["PATH"];
            path.Should().Contain("nginx");
            path.Should().Contain("1.26.2");
            path.Should().Contain("bin");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 档案 Requires：启动时把依赖模块的环境一并注入（RabbitMQ 的 erl/ERLANG_HOME 在 Erlang 包里）。
    /// </summary>
    [Fact(DisplayName = "启动 → 依赖模块环境注入（ERLANG_HOME + PATH）")]
    public async Task Start_MergesRequiredModuleEnvironment()
    {
        // Given:RabbitMQ 声明 requires:[erlang]，两个模块都已安装
        const string rabbitmqProfile =
            """{"module":{"app":"rabbitmq","category":"CacheAndQueue","displayName":"RabbitMQ"},"versionProbe":{"command":"rabbitmqctl","arguments":["version"],"regex":"(\\d+\\.\\d+\\.\\d+)"},"platforms":{"win":{"package":{"app":"rabbitmq"},"binLayout":["{root}/sbin/rabbitmq-server.bat"],"startTemplate":"run","requires":["erlang"],"ports":[5672],"stopMode":"graceful"},"linux":{"package":{"app":"rabbitmq","libcVariants":["glibc","musl"]},"binLayout":["{root}/sbin/rabbitmq-server"],"startTemplate":"run","requires":["erlang"],"ports":[5672],"stopMode":"graceful"},"macos":{"package":{"app":"rabbitmq"},"binLayout":["{root}/sbin/rabbitmq-server"],"startTemplate":"run","requires":["erlang"],"ports":[5672],"stopMode":"graceful"}}}""";
        const string erlangProfile =
            """{"module":{"app":"erlang","category":"Language","displayName":"Erlang"},"versionProbe":{"command":"erl","arguments":["-version"],"regex":"(\\d+\\.\\d+\\.\\d+)"},"platforms":{"win":{"package":{"app":"erlang"},"binLayout":["{root}/bin/erl.exe"],"startTemplate":"run","stopMode":"graceful"},"linux":{"package":{"app":"erlang","libcVariants":["glibc"]},"binLayout":["{root}/bin/erl"],"startTemplate":"run","stopMode":"graceful"},"macos":{"package":{"app":"erlang"},"binLayout":["{root}/bin/erl"],"startTemplate":"run","stopMode":"graceful"}}}""";

        var fx = await TestFixture.BuildAsync(
            extraProfiles: [("RabbitMQ", rabbitmqProfile), ("Erlang", erlangProfile)]);
        await fx.RegisterInstalledAsync("erlang", "28.5.0.10");
        await fx.RegisterInstalledAsync("rabbitmq", "4.4.1");
        try
        {
            // When:启动 RabbitMQ
            var result = await fx.Coordinator.StartAsync(
                new ModuleFlag("rabbitmq"), "4.4.1", OperationSource.User, CancellationToken.None);

            // Then:子进程环境里既有 Erlang 的 ERLANG_HOME，也有它 bin 的 PATH 段
            result.Succeeded.Should().BeTrue(result.Error?.Message);
            var env = fx.Executor.LastSpawnRequest!.Environment;
            env.Should().ContainKey("ERLANG_HOME");
            env["ERLANG_HOME"].Should().Contain("erlang");
            env["PATH"].Should().Contain("erlang");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>版本切换：从运行中版本切换到新版本（A4，验收清单 4）。</summary>
    [Fact(DisplayName = "版本切换 → 停旧启新，运行态为新版本")]
    public async Task SwitchVersion_StopsOldStartsNew()
    {
        // Given:nginx 1.26.2 已安装并运行，1.27.0 也已安装
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.RegisterInstalledAsync("nginx", "1.27.0");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        try
        {
            // When:切换到 1.27.0（验收清单 2：≤200ms）
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await fx.Coordinator.SwitchVersionAsync(
                new ModuleFlag("nginx"), "1.27.0", OperationSource.User, CancellationToken.None);
            sw.Stop();

            // Then:成功 + 运行态为新版本 + 2 次 SpawnTree（旧停新启）+ ≤200ms
            result.Succeeded.Should().BeTrue();
            sw.ElapsedMilliseconds.Should().BeLessThanOrEqualTo(200,
                "版本切换须 ≤200ms（验收清单 2；Stub 执行器无真实进程开销）");
            var runtime = fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx"));
            runtime.Should().NotBeNull();
            runtime!.Version.Should().Be("1.27.0");
            fx.Executor.SpawnCount.Should().Be(2);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>版本切换到未安装版本 → 失败（A4，验收清单 4 + 9 包联动）。</summary>
    [Fact(DisplayName = "版本切换到未安装版本 → Fail(notInstalled)")]
    public async Task SwitchVersion_NotInstalled_ReturnsFail()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        try
        {
            var result = await fx.Coordinator.SwitchVersionAsync(
                new ModuleFlag("nginx"), "9.9.9", OperationSource.User, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Code.Should().Be("app.service.notInstalled");
            // 旧版本已停止（切换失败不回滚，上报真实状态）
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 无 StopCommand 的服务停止 → 直接 KillTree 回退（验收清单 1 三平台启停覆盖）。
    /// PHP-FPM 无 admin 停止子命令，stopMode=graceful 但不声明 StopCommand，
    /// 停止时应跳过 RunAsync 直接走 KillTree（与 nginx/mysql 的 graceful 路径互补）。
    /// </summary>
    [Fact(DisplayName = "无 StopCommand 停止 → KillTree 回退（PHP-FPM 场景）")]
    public async Task Stop_NoStopCommand_FallsBackToKillTree()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("php", "8.3.11");
        await fx.Coordinator.StartAsync(new ModuleFlag("php"), "8.3.11", OperationSource.User, CancellationToken.None);
        try
        {
            var result = await fx.Coordinator.StopAsync(
                new ModuleFlag("php"), OperationSource.User, CancellationToken.None);

            // 断言：无 StopCommand → 不走 RunAsync，直接 KillTree
            result.Succeeded.Should().BeTrue();
            fx.Executor.RunCount.Should().Be(0, "PHP 无 StopCommand，不应尝试 admin 停止命令");
            fx.Executor.KillCount.Should().Be(1, "应直接走 KillTree 树杀");
            fx.Coordinator.GetRuntimeState(new ModuleFlag("php")).Should().BeNull();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 版本切换不影响其他正在运行的服务（验收清单 2 在跑服务不受影响）。
    /// 切换 nginx 版本时，php 的运行态应保持不变（独立 flag 单飞，互不干扰）。
    /// </summary>
    [Fact(DisplayName = "版本切换 → 其他在跑服务不受影响")]
    public async Task SwitchVersion_OtherServiceUnaffected()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.RegisterInstalledAsync("nginx", "1.27.0");
        await fx.RegisterInstalledAsync("php", "8.3.11");
        // 两个服务都在运行
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        await fx.Coordinator.StartAsync(new ModuleFlag("php"), "8.3.11", OperationSource.User, CancellationToken.None);
        try
        {
            // 切换 nginx 版本
            var result = await fx.Coordinator.SwitchVersionAsync(
                new ModuleFlag("nginx"), "1.27.0", OperationSource.User, CancellationToken.None);

            // 断言：nginx 切换成功 + php 运行态不受影响（仍 Running，PID 不变）
            result.Succeeded.Should().BeTrue();
            var phpRuntime = fx.Coordinator.GetRuntimeState(new ModuleFlag("php"));
            phpRuntime.Should().NotBeNull();
            phpRuntime!.State.Should().Be(ServiceRunState.Running);
            phpRuntime.Pid.Should().Be(StubCommandExecutor.StubPid, "php 进程未被触碰");
            phpRuntime.Version.Should().Be("8.3.11");
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>启动后 PID 文件已持久化（A11 运行态登记，验收清单 5）。</summary>
    [Fact(DisplayName = "启动 → PID 文件持久化到 runtime 目录")]
    public async Task Start_PersistsPidFile()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        try
        {
            await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);

            // 断言：runtime/nginx.json 文件存在。
            var pidFile = Path.Combine(fx.Root, "runtime", "nginx.json");
            File.Exists(pidFile).Should().BeTrue();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>停止后 PID 文件已删除（A11 持久化清理，验收清单 5）。</summary>
    [Fact(DisplayName = "停止 → PID 文件删除")]
    public async Task Stop_RemovesPidFile()
    {
        var fx = await TestFixture.BuildAsync();
        await fx.RegisterInstalledAsync("nginx", "1.26.2");
        await fx.Coordinator.StartAsync(new ModuleFlag("nginx"), "1.26.2", OperationSource.User, CancellationToken.None);
        try
        {
            await fx.Coordinator.StopAsync(new ModuleFlag("nginx"), OperationSource.User, CancellationToken.None);

            var pidFile = Path.Combine(fx.Root, "runtime", "nginx.json");
            File.Exists(pidFile).Should().BeFalse();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>启动对账：持久化 PID 文件的进程已死 → 清理孤儿（A11，验收清单 5）。</summary>
    [Fact(DisplayName = "对账 → 死进程 PID 文件被清理")]
    public async Task Reconcile_DeadProcess_CleansOrphan()
    {
        // Given：预先写入一个假 PID 的运行态文件（StubPid=12345 几乎不可能存活）
        var fx = await TestFixture.BuildAsync();
        await fx.WriteRuntimeFileAsync("nginx", "1.26.2", StubCommandExecutor.StubPid);
        try
        {
            // When：对账
            var result = await fx.Coordinator.ReconcileAsync(CancellationToken.None);

            // Then：清理 1 个孤儿，未恢复任何运行态
            result.Cleaned.Should().Be(1);
            result.Adopted.Should().Be(0);
            fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx")).Should().BeNull();
            // PID 文件已删
            File.Exists(Path.Combine(fx.Root, "runtime", "nginx.json")).Should().BeFalse();
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>启动对账：持久化 PID 文件的进程仍存活 → 恢复运行态（A11，验收清单 5）。</summary>
    [Fact(DisplayName = "对账 → 存活进程恢复运行态（Adopted）")]
    public async Task Reconcile_AliveProcess_Adopts()
    {
        // Given：写入当前测试进程 PID（必然存活）的运行态文件
        var fx = await TestFixture.BuildAsync();
        await fx.WriteRuntimeFileAsync("nginx", "1.26.2", System.Environment.ProcessId);
        try
        {
            // When：对账
            var result = await fx.Coordinator.ReconcileAsync(CancellationToken.None);

            // Then：恢复 1 个运行态，状态为 Adopted
            result.Adopted.Should().Be(1);
            result.Cleaned.Should().Be(0);
            var runtime = fx.Coordinator.GetRuntimeState(new ModuleFlag("nginx"));
            runtime.Should().NotBeNull();
            runtime!.State.Should().Be(ServiceRunState.Adopted);
            runtime.Pid.Should().Be(System.Environment.ProcessId);
        }
        finally { await fx.DisposeAsync(); }
    }

    /// <summary>
    /// 测试夹具：装配 Coordinator 全部依赖（真实 KeyedLock/EventBus/Store/Index + Stub 执行器）。
    /// 手写 stub 避免引入 mock 框架（P12 复用优先：不新增依赖）。
    /// </summary>
    internal sealed class TestFixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly PackageComposition _composition;
        private readonly RuntimeStore _runtimeStore;
        private readonly PlatformProfileIndex _profiles;

        public LifecycleCoordinator Coordinator { get; }
        public StubCommandExecutor Executor { get; }
        /// <summary>组合根（卸载链路用：Manager.UninstallAsync / ListAsync 需与协调器共用同一个 store 与 paths）。</summary>
        public PackageComposition Composition => _composition;
        public ConcurrentQueue<DomainEvent> Events { get; } = new();
        /// <summary>临时运行根目录（测试断言 PID 文件/shim 路径用）。</summary>
        public string Root => _root;
        /// <summary>shim 目录（P4 结转 A4/I5 断言用）。</summary>
        public string ShimsDir { get; }

        private TestFixture(string root, PackageComposition composition,
            LifecycleCoordinator coordinator, StubCommandExecutor executor, IEventBus bus,
            RuntimeStore runtimeStore, string shimsDir, PlatformProfileIndex profiles)
        {
            _root = root;
            _composition = composition;
            _profiles = profiles;
            Coordinator = coordinator;
            Executor = executor;
            _runtimeStore = runtimeStore;
            ShimsDir = shimsDir;
            // 订阅事件总线，收集所有领域事件供断言（状态 + 告警）。
            bus.Subscribe<ServiceStatusChanged>((e, _) => { Events.Enqueue(e); return Task.CompletedTask; });
            bus.Subscribe<ServiceAlerted>((e, _) => { Events.Enqueue(e); return Task.CompletedTask; });
        }

        /// <summary>装配夹具：临时目录 + 索引 + Profile + 协调器。</summary>
        /// <param name="stopExitWindow">
        /// graceful 停止后的等退出窗口。默认 TimeSpan.Zero（Stub 的 WaitForExitAsync 是常驻语义，
        /// 等不到真退出，跳过等待才能让既有用例语义不变）；测「等真退出」的用例显式传正数。
        /// </param>
        /// <param name="portPrivileges">端口特权探针（null=不判定，等价于接入前行为）。</param>
        public static async Task<TestFixture> BuildAsync(
            TimeSpan? stopExitWindow = null, IPortPrivilegeProbe? portPrivileges = null,
            IReadOnlyList<(string Dir, string Json)>? extraProfiles = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "flyenv-lc-" + System.Guid.NewGuid().ToString("N"));
            var logger = LoggingBootstrapper.Configure();
            var registry = new BackgroundTaskRegistry();
            var events = new EventBus(logger, registry);
            var paths = new PathConfiguration(root);
            var composition = PackageComposition.Build(paths, events);

            // 创建 Profiles/Nginx/PlatformProfile.json（三平台节必填，校验器强校验；
            // binLayout 用 {root} 占位，Stub 执行器不真起进程）。
            var profilesDir = Path.Combine(root, "Profiles", "Nginx");
            Directory.CreateDirectory(profilesDir);
            await File.WriteAllTextAsync(Path.Combine(profilesDir, "PlatformProfile.json"),
                """{"module":{"app":"nginx","category":"WebServer","displayName":"Nginx"},"versionProbe":{"command":"nginx","arguments":["-v"],"regex":"nginx/(\\d+\\.\\d+\\.\\d+)"},"platforms":{"win":{"package":{"app":"nginx"},"binLayout":["{root}/nginx.exe"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/nginx.exe","stopArguments":["-s","quit"],"ports":[80,443]},"linux":{"package":{"app":"nginx","libcVariants":["glibc","musl"]},"binLayout":["{root}/sbin/nginx"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/sbin/nginx","stopArguments":["-s","quit"],"ports":[80,443]},"macos":{"package":{"app":"nginx"},"binLayout":["{root}/sbin/nginx"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/sbin/nginx","stopArguments":["-s","quit"],"ports":[80,443]}}}""",
                CancellationToken.None);

            // PHP 档案：stopMode=graceful 但无 StopCommand（PHP-FPM 无 admin 停止子命令），
            // 验证停止时直接走 KillTree 回退（验收清单 1 三平台启停覆盖）。
            var phpProfilesDir = Path.Combine(root, "Profiles", "Php");
            Directory.CreateDirectory(phpProfilesDir);
            await File.WriteAllTextAsync(Path.Combine(phpProfilesDir, "PlatformProfile.json"),
                """{"module":{"app":"php","category":"Language","displayName":"PHP"},"versionProbe":{"command":"php","arguments":["-n","-v"],"regex":"(\\d+\\.\\d+\\.\\d+)"},"platforms":{"win":{"package":{"app":"php"},"binLayout":["{root}/php.exe"],"startTemplate":"run","stopMode":"graceful"},"linux":{"package":{"app":"php","libcVariants":["glibc","musl"]},"binLayout":["{root}/sbin/php-fpm"],"startTemplate":"run","stopMode":"graceful"},"macos":{"package":{"app":"php"},"binLayout":["{root}/sbin/php-fpm"],"startTemplate":"run","stopMode":"graceful"}}}""",
                CancellationToken.None);

            // MySQL 档案：stopArguments 含 {root} 占位符，验证优雅停止参数也做渲染
            // （真实 mysqladmin 只有拿到 --defaults-file 绝对路径才会正常关闭）。
            var mysqlProfilesDir = Path.Combine(root, "Profiles", "Mysql");
            Directory.CreateDirectory(mysqlProfilesDir);
            await File.WriteAllTextAsync(Path.Combine(mysqlProfilesDir, "PlatformProfile.json"),
                """{"module":{"app":"mysql","category":"DataBaseServer","displayName":"MySQL"},"versionProbe":{"command":"mysqld","arguments":["--version"],"regex":"(\\d+\\.\\d+\\.\\d+)"},"platforms":{"win":{"package":{"app":"mysql"},"binLayout":["{root}/bin/mysqld.exe"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/bin/mysqladmin.exe","stopArguments":["--defaults-file={root}/my.ini","shutdown"],"ports":[3306]},"linux":{"package":{"app":"mysql","libcVariants":["glibc","musl"]},"binLayout":["{root}/bin/mysqld"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/bin/mysqladmin","stopArguments":["--defaults-file={root}/my.ini","shutdown"],"ports":[3306]},"macos":{"package":{"app":"mysql"},"binLayout":["{root}/bin/mysqld"],"startTemplate":"run","stopMode":"graceful","stopCommand":"{root}/bin/mysqladmin","stopArguments":["--defaults-file={root}/my.ini","shutdown"],"ports":[3306]}}}""",
                CancellationToken.None);

            // 可选档案（如 RabbitMQ + Erlang）：验依赖环境注入时由用例灌入。
            foreach (var (dir, json) in extraProfiles ?? Array.Empty<(string, string)>())
            {
                var extraDir = Path.Combine(root, "Profiles", dir);
                Directory.CreateDirectory(extraDir);
                await File.WriteAllTextAsync(Path.Combine(extraDir, "PlatformProfile.json"), json, CancellationToken.None);
            }

            var profiles = new PlatformProfileIndex(Path.Combine(root, "Profiles"));
            await profiles.LoadAsync(CancellationToken.None);

            var executor = new StubCommandExecutor();
            var keyedLock = new KeyedLock();
            // 环境注入注册表：灌入 nginx 贡献（PATH 段 bin），验证 I5 渲染。
            var envContributions = new EnvironmentContributionRegistry();
            envContributions.Register(ModuleEnvironmentContributions.All);
            // 运行态存储（A11）：真实文件持久化，验证启动对账。
            var runtimeStore = new RuntimeStore(paths);
            // shim 目录（P4 结转 A4/I5）：验证启动/切换后 shim 指向当前版本。
            var shimsDir = Path.Combine(root, "shims");
            var coordinator = new LifecycleCoordinator(
                keyedLock, events, executor, composition.Store, profiles, envContributions, runtimeStore, composition.Platform, logger, shimsDir,
                livenessWindow: TimeSpan.Zero, // 测试：跳过存活等待（Stub 以 ProcessAlive 可控）
                stopExitWindow: stopExitWindow ?? TimeSpan.Zero,
                portPrivileges: portPrivileges);

            return new TestFixture(root, composition, coordinator, executor, events, runtimeStore, shimsDir, profiles);
        }

        /// <summary>在索引中登记一个 Installed 包条目（模拟已安装）。</summary>
        public Task RegisterInstalledAsync(string app, string version)
        {
            var extractDir = Path.Combine(_root, "modules", app, version);
            Directory.CreateDirectory(extractDir);

            // 造出「已安装」必然具备的可执行文件。
            // 为什么必须造：启动前会校验 binLayout 指向的文件真实存在（不存在时报错会带上实际布局）。
            // 只建空目录的话，这条校验会把所有既有用例变成「可执行文件不存在」——
            // 那不是产品回归，而是夹具不忠实：真实的 Installed 条目一定是解压出了二进制的。
            CreateBinPlaceholder(app, extractDir);

            var id = PackageManager.BuildIdentity(new ModuleFlag(app), version, _composition.Platform);
            return _composition.Store.RegisterAsync(new PackageIndexEntry
            {
                Identity = id,
                State = PackageState.Installed,
                ExtractDir = extractDir,
                ZipPath = string.Empty,
                Url = string.Empty,
            }, CancellationToken.None);
        }

        // 按档案的 binLayout 造一个空的可执行文件（Unix 上给 0755）。
        private void CreateBinPlaceholder(string app, string extractDir)
        {
            var profile = _profiles.TryResolve(new ModuleFlag(app));
            if (profile is null)
                return;
            var section = new PlatformProfileResolver().Resolve(profile, _composition.Platform, out _);
            var binPath = section is null ? null : ServiceBinPath.Render(extractDir, section.BinLayout);
            if (binPath is null)
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(binPath)!);
            File.WriteAllText(binPath, string.Empty);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(binPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            // startCommand 指向的常驻入口也要造出来（PostgreSQL 的 binLayout 是 pg_ctl，
            // 真正常驻的是 postgres）：否则全模块矩阵会把它误判成"启动入口不存在"。
            var startPath = section is null ? null : ServiceBinPath.RenderSingle(extractDir, section.StartCommand);
            if (startPath is not null && !string.Equals(startPath, binPath, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(startPath)!);
                File.WriteAllText(startPath, string.Empty);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(startPath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _composition.Dispose();
            try { Directory.Delete(_root, recursive: true); }
            catch (Exception) { /* 忽略清理异常 */ }
        }

        /// <summary>直接写入运行态 PID 文件（模拟上次会话持久化的运行态，供对账测试）。</summary>
        /// <remarks>复用真实 RuntimeStore.SaveAsync，保证序列化格式与对账读路径一致。</remarks>
        public async Task WriteRuntimeFileAsync(string app, string version, int pid, IReadOnlyList<int>? ports = null)
        {
            var entry = new ServiceRuntimeEntry
            {
                Flag = new ModuleFlag(app), Version = version, Pid = pid,
                State = ServiceRunState.Running, StartedAt = DateTimeOffset.UtcNow,
                InstallPath = Path.Combine(_root, "modules", app, version),
                Ports = ports ?? Array.Empty<int>(),
            };
            await _runtimeStore.SaveAsync(entry, CancellationToken.None);
        }
    }

    // StubCommandExecutor 已提取为项目级共享类（StubCommandExecutor.cs，站点测试共用）。
}
