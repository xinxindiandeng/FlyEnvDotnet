using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.Application.Tests;

/// <summary>
/// A11 包对账器测试（P2 验收清单 5）。
/// 场景：
/// 1. 磁盘有、索引无 → 补登 Installed
/// 2. 磁盘无、索引有 Installed → 移除索引条目
/// 3. 磁盘有、索引有 → 幂等无变化
/// </summary>
public class PackageReconcilerTests
{
    /// <summary>磁盘有包目录但索引无 → 对账后补登。</summary>
    [Fact(DisplayName = "对账补登：磁盘有 / 索引无 → 新增 Installed 条目")]
    public async Task Reconcile_DiskHasIndexMissing_AddsEntry()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-rc-" + System.Guid.NewGuid().ToString("N"));
        var logger = LoggingBootstrapper.Configure();
        var registry = new BackgroundTaskRegistry();
        var events = new EventBus(logger, registry);
        var paths = new PathConfiguration(root);
        using var composition = PackageComposition.Build(paths, events);

        // 手动在 modules 下创建一个包目录（模拟手动拷入）
        Directory.CreateDirectory(Path.Combine(paths.ModulesDir, "nginx", "1.26.2"));

        var result = await composition.Reconciler.ReconcileAsync(CancellationToken.None);
        result.Added.Should().Be(1);
        result.Removed.Should().Be(0);

        // 验证索引中已补登
        var entries = await composition.Manager.ListAsync(null, CancellationToken.None);
        entries.Should().Contain(e => e.Identity.App.Name == "nginx" && e.Identity.Version == "1.26.2" && e.State == PackageState.Installed);

        composition.Dispose();
        Directory.Delete(root, recursive: true);
    }

    /// <summary>磁盘无包目录但索引有 Installed → 对账后移除。</summary>
    [Fact(DisplayName = "对账移除：磁盘无 / 索引有 Installed → 移除索引条目")]
    public async Task Reconcile_DiskMissingIndexHas_RemovesEntry()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-rc-" + System.Guid.NewGuid().ToString("N"));
        var logger = LoggingBootstrapper.Configure();
        var registry = new BackgroundTaskRegistry();
        var events = new EventBus(logger, registry);
        var paths = new PathConfiguration(root);
        using var composition = PackageComposition.Build(paths, events);

        // 先在索引中注册一个 Installed 条目（但磁盘无对应目录）
        var id = PackageManager.BuildIdentity(
            new Core.ModuleContracts.ModuleFlag("redis"),
            "7.4.0",
            composition.Platform);
        await composition.Manager.RemoveAsync(id, CancellationToken.None); // 确保干净
        // 手动注册一个 Installed 条目
        var store = composition.Manager; // 经 ListAsync/RemoveAsync 间接操作
        // 直接用 Reconciler 不行——需要经 store 注册
        // 用更简单的方式：先创建目录+对账补登，再删目录+再对账
        Directory.CreateDirectory(Path.Combine(paths.ModulesDir, "redis", "7.4.0"));
        await composition.Reconciler.ReconcileAsync(CancellationToken.None); // 补登
        Directory.Delete(Path.Combine(paths.ModulesDir, "redis", "7.4.0"), recursive: true); // 模拟手动删除

        var result = await composition.Reconciler.ReconcileAsync(CancellationToken.None);
        result.Added.Should().Be(0);
        result.Removed.Should().Be(1);

        // 验证索引中已移除
        var entries = await composition.Manager.ListAsync(null, CancellationToken.None);
        entries.Should().NotContain(e => e.Identity.App.Name == "redis" && e.Identity.Version == "7.4.0");

        composition.Dispose();
        Directory.Delete(root, recursive: true);
    }

    /// <summary>磁盘有、索引也有 → 对账幂等。</summary>
    [Fact(DisplayName = "对账幂等：磁盘有 / 索引也有 → 无变化")]
    public async Task Reconcile_BothPresent_NoChange()
    {
        var root = Path.Combine(Path.GetTempPath(), "flyenv-rc-" + System.Guid.NewGuid().ToString("N"));
        var logger = LoggingBootstrapper.Configure();
        var registry = new BackgroundTaskRegistry();
        var events = new EventBus(logger, registry);
        var paths = new PathConfiguration(root);
        using var composition = PackageComposition.Build(paths, events);

        // 创建目录 + 对账补登
        Directory.CreateDirectory(Path.Combine(paths.ModulesDir, "mysql", "8.4.2"));
        await composition.Reconciler.ReconcileAsync(CancellationToken.None);

        // 再次对账 → 无变化
        var result = await composition.Reconciler.ReconcileAsync(CancellationToken.None);
        result.Added.Should().Be(0);
        result.Removed.Should().Be(0);

        composition.Dispose();
        Directory.Delete(root, recursive: true);
    }
}
