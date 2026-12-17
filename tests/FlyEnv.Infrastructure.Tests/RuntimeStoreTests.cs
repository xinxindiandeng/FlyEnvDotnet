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

    /// <summary>边写边读：读者只会看到完整的新旧快照，不会因截断读到空列表或解析失败。</summary>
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
                if (all.Count != 1)
                    violations.Add($"条目数={all.Count}");
                else if (all[0].Version is not ("1.0.0" or "2.0.0"))
                    violations.Add($"版本={all[0].Version}");
            }
        });

        try
        {
            for (var i = 0; i < 40; i++)
                await store.SaveAsync(Entry(i % 2 == 0 ? "1.0.0" : "2.0.0", 100 + i), CancellationToken.None);
        }
        finally
        {
            stop.Cancel();
            await reader;
        }

        violations.Should().BeEmpty("并发读写不得看到空/半截的运行态");
        Directory.GetFiles(Path.Combine(_root, "runtime"), "*.tmp").Should().BeEmpty();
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
