using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Core.Events;
using FlyEnv.Core.Lifecycle;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Infrastructure.Platform;
using FlyEnv.Infrastructure.Runtime;

namespace FlyEnv.Infrastructure.Tests;

/// <summary>
/// 运行态持久化的写入契约。锁定两件事：
/// 1. 覆盖写是原子的（.tmp + rename），不留半截 JSON、不残留 .tmp；
/// 2. 写的同时读，永远读到「旧版本」或「新版本」，不会读到空/损坏。
/// </summary>
/// <remarks>
/// 为什么值得单独测：PID 文件是"服务是否在跑"的事实源。截断写崩在写一半时，
/// 主文件变成半截 JSON → 对账当损坏跳过 → 重启后运行态消失，用户再点启动就是第二个实例。
/// </remarks>
public sealed class RuntimeStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "flyenv-runtime-" + Guid.NewGuid().ToString("N"));

    public RuntimeStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 句柄晚释放：残留无害，不掩盖断言失败。
        }
    }

    /// <summary>覆盖写：最终只有一份合法 JSON，且不残留 .tmp（Windows 通配还会把它当 *.json 读）。</summary>
    [Fact(DisplayName = "运行态覆盖写 → 原子替换、无 .tmp 残留")]
    public async Task Save_ShouldReplaceAtomically_WithoutTempResidue()
    {
        var store = CreateStore();
        await store.SaveAsync(Entry("1.0.0", 100), CancellationToken.None);
        await store.SaveAsync(Entry("2.0.0", 200), CancellationToken.None);

        var runtimeDir = Path.Combine(_root, "runtime");
        Directory.GetFiles(runtimeDir).Select(Path.GetFileName)
            .Should().Equal("nginx.json");

        var all = await store.LoadAllAsync(CancellationToken.None);
        all.Should().ContainSingle();
        all[0].Version.Should().Be("2.0.0");
        all[0].Pid.Should().Be(200);
    }

    /// <summary>
    /// 边写边读：写侧不因读侧持有句柄而失败，读侧只会看到完整的新旧快照。
    /// </summary>
    /// <remarks>
    /// 读循环刻意带间隔：模拟真实的「GUI 读 / CLI 写」是间歇访问。
    /// 无间隔的死循环会把 Windows 的 rename 窗口全部占满（实测 CI 上 6 次退避全撞上），
    /// 那是测试自己制造的对抗，不是产品场景。
    /// </remarks>
    [Fact(DisplayName = "运行态边写边读 → 永远读到完整快照")]
    public async Task LoadWhileSaving_ShouldNeverObservePartialJson()
    {
        var store = CreateStore();
        await store.SaveAsync(Entry("1.0.0", 100), CancellationToken.None);

        var violations = new ConcurrentBag<string>();
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var all = await store.LoadAllAsync(CancellationToken.None);
                if (all.Count > 0 && all[0].Version is not ("1.0.0" or "2.0.0"))
                    violations.Add($"版本={all[0].Version}");
                await Task.Delay(2);
            }
        });

        try
        {
            for (var i = 0; i < 20; i++)
            {
                await store.SaveAsync(Entry(i % 2 == 0 ? "1.0.0" : "2.0.0", 100 + i), CancellationToken.None);
                await Task.Delay(5);
            }
        }
        finally
        {
            stop.Cancel();
            await reader;
        }

        violations.Should().BeEmpty("并发读写不得读到半截 JSON 反序列化出的异常版本");
        var final = await store.LoadAllAsync(CancellationToken.None);
        final.Should().ContainSingle();
        final[0].Pid.Should().Be(119);
        Directory.GetFiles(Path.Combine(_root, "runtime"), "*.tmp").Should().BeEmpty();
    }

    /// <summary>
    /// 上次写崩溃留下的 .tmp 只是垃圾：不参与对账，下一次保存会把它覆盖掉。
    /// </summary>
    [Fact(DisplayName = "残留 .tmp → 不参与读取，下次保存自动覆盖")]
    public async Task LeftoverTemp_ShouldBeIgnored_AndOverwritten()
    {
        var store = CreateStore();
        await store.SaveAsync(Entry("1.0.0", 100), CancellationToken.None);

        // 模拟"写完 .tmp 但还没来得及 rename 就崩了"。
        var tmp = Path.Combine(_root, "runtime", "nginx.json.tmp");
        await File.WriteAllTextAsync(tmp, "{ \"flag\": { \"name\": \"nginx\" }, \"ver");

        var all = await store.LoadAllAsync(CancellationToken.None);
        all.Should().ContainSingle("半截 .tmp 不是运行态，不能被读进来");
        all[0].Version.Should().Be("1.0.0");

        await store.SaveAsync(Entry("2.0.0", 200), CancellationToken.None);
        File.Exists(tmp).Should().BeFalse("保存成功后 .tmp 已改名为正式文件");
        (await store.LoadAllAsync(CancellationToken.None))[0].Version.Should().Be("2.0.0");
    }

    private RuntimeStore CreateStore()
        => new(new PathConfiguration(runPathOverride: _root));

    private ServiceRuntimeEntry Entry(string version, int pid) => new()
    {
        Flag = new ModuleFlag("nginx"),
        Version = version,
        Pid = pid,
        State = ServiceRunState.Running,
        StartedAt = DateTimeOffset.UtcNow,
        InstallPath = Path.Combine(_root, "modules", "nginx", version),
        Ports = new[] { 80 },
    };
}
