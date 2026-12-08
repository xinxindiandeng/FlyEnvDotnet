using System.IO.Compression;
using FluentAssertions;
using FlyEnv.Application.Concurrency;
using FlyEnv.Application.Events;
using FlyEnv.Application.Logging;
using FlyEnv.Application.Packages;
using FlyEnv.Core.Events;
using FlyEnv.Core.ExtensionContracts;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.PackageContracts;
using FlyEnv.Infrastructure.Platform;

namespace FlyEnv.Application.Tests;

/// <summary>
/// 卸载链路：删解压目录 + 移索引 + 广播事件，以及"路径不托管就拒绝"的安全边界。
/// <para>
/// 为什么单独一组：上一版"卸载"只删索引条目，磁盘文件全留着——<c>ModuleInstallProbe</c>
/// 仍判"已安装"，配置/日志页签不消失、磁盘不回收。所以这里既要证明"真删了"，
/// 也要证明"删之前确实校验过边界"，两者缺一都会退回到那个假卸载。
/// </para>
/// </summary>
public sealed class PackageManagerUninstallTests
{
    private const string Version = "php-8.2.0"; // LocalDir 源版本 = 文件名去扩展名

    private static (PackageComposition Composition, BackgroundTaskRegistry Registry, string Root) Build()
    {
        var root = Path.Combine(Path.GetTempPath(), "pm-uninstall-" + Guid.NewGuid().ToString("N"));
        var zipDir = Path.Combine(root, "zips");
        Directory.CreateDirectory(zipDir);
        using (var archive = ZipFile.Open(Path.Combine(zipDir, Version + ".zip"), ZipArchiveMode.Create))
            archive.CreateEntry("bin/php").Open().Write(System.Text.Encoding.UTF8.GetBytes("php-bin"));

        var registry = new BackgroundTaskRegistry();
        var events = new EventBus(LoggingBootstrapper.Configure(), registry);
        var composition = PackageComposition.Build(new PathConfiguration(root), events, new[]
        {
            new CustomSourceConfig { SourceId = "local.test", Kind = PackageSourceKind.LocalDir, LocalDir = zipDir },
        });
        return (composition, registry, root);
    }

    private static async Task CleanupAsync(string root, PackageComposition composition, BackgroundTaskRegistry registry)
    {
        composition.Dispose();
        await registry.CancelAllAsync();
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
        catch (Exception ex) when (ex is DirectoryNotFoundException or IOException) { /* 临时目录残留可接受 */ }
    }

    [Fact(DisplayName = "卸载：删掉解压目录、移走索引、广播 uninstalled")]
    public async Task Uninstall_RemovesDirectoryEntryAndPublishesEvent()
    {
        var (composition, registry, root) = Build();
        try
        {
            var flag = new ModuleFlag("php");
            var versions = await composition.Manager.FetchVersionsAsync(flag, composition.Platform, CancellationToken.None);
            var target = versions.First(v => v.Version == Version);
            var install = await composition.Manager.InstallAsync(
                target, flag, composition.Platform, null, CancellationToken.None);
            install.Succeeded.Should().BeTrue($"前置安装必须成功，否则卸载测不到东西；Error='{install.Error}'");

            var entry = (await composition.Manager.ListAsync(flag, CancellationToken.None)).Single();
            var extractDir = entry.ExtractDir;
            Directory.Exists(extractDir).Should().BeTrue("安装完解压目录必须真的落盘");

            var kinds = new List<string>();
            using (composition.Events.Subscribe<PackageEvent>((e, _) =>
                   {
                       lock (kinds) kinds.Add(e.Kind);
                       return Task.CompletedTask;
                   }))
            {
                var result = await composition.Manager.UninstallAsync(entry.Identity, CancellationToken.None);

                result.Succeeded.Should().BeTrue($"卸载失败：{result.Error}");

                // 事件投递是**通道异步消费**（EventBus 每订阅者一个 BoundedChannel，读循环在后台任务里），
                // PublishAsync 写完通道就返回，所以这里**不能**紧接着断言——那样是在赌调度顺序。
                // 实测症状：Linux 腿偶发红，且失败消息自相矛盾
                //   Expected kinds {"uninstalled"} to contain "uninstalled"
                // （判定时集合还是空的，FluentAssertions 渲染消息时才被后台循环填上）。
                var published = await WaitUntilAsync(() =>
                {
                    lock (kinds) return kinds.Count > 0;
                });
                published.Should().BeTrue("uninstalled 事件必须送达（界面靠它收起配置/日志页签）");
            }

            Directory.Exists(extractDir).Should().BeFalse("卸载必须删磁盘目录——只删索引就是上一版的假卸载");
            (await composition.Manager.ListAsync(flag, CancellationToken.None)).Should().BeEmpty();
            lock (kinds) kinds.Should().Contain(PackageEventKinds.Uninstalled, "界面靠这个事件收起配置/日志页签");
        }
        finally
        {
            await CleanupAsync(root, composition, registry);
        }
    }

    // 等异步投递落地（事件总线是通道消费，不是同步回调）。超时=2s：够后台循环跑几千轮，
    // 又短到"真的丢了"时能快速失败而不是把整轮测试拖住。
    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(2));
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(10).ConfigureAwait(false);
        }
        return condition();
    }

    [Fact(DisplayName = "卸载：解压目录不在托管根下 → 拒绝删除，索引也保持不动")]
    public async Task Uninstall_RefusesUnmanagedDirectory()
    {
        var (composition, registry, root) = Build();
        var outside = Path.Combine(root, "user-files");
        try
        {
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "important.txt"), "别删我");

            var flag = new ModuleFlag("php");
            var identity = PackageManager.BuildIdentity(flag, Version, composition.Platform);
            // 伪造一条"安装记录"，指向托管根之外的目录：真实事故形态是索引被写坏/被手工改。
            await composition.Store.RegisterAsync(new PackageIndexEntry
            {
                Identity = identity,
                State = PackageState.Installed,
                ExtractDir = outside,
                ZipPath = string.Empty,
                Url = "https://example.invalid/php.zip",
            }, CancellationToken.None);

            var result = await composition.Manager.UninstallAsync(identity, CancellationToken.None);

            result.Succeeded.Should().BeFalse("不托管的路径必须拒绝，宁可不卸也不能删错");
            result.Error!.Code.Code.Should().Be("pkg.uninstall.unsafePath");
            Directory.Exists(outside).Should().BeTrue("用户目录里的文件不能被碰");
            File.Exists(Path.Combine(outside, "important.txt")).Should().BeTrue();
            (await composition.Manager.ListAsync(flag, CancellationToken.None))
                .Should().ContainSingle("拒绝删除时不能顺手把索引也删掉，否则用户失去这条记录");
        }
        finally
        {
            await CleanupAsync(root, composition, registry);
        }
    }

    [Fact(DisplayName = "卸载：未登记的包 → 如实报 notFound，不静默成功")]
    public async Task Uninstall_UnknownPackage_ReportsNotFound()
    {
        var (composition, registry, root) = Build();
        try
        {
            var identity = PackageManager.BuildIdentity(new ModuleFlag("php"), "9.9.9", composition.Platform);

            var result = await composition.Manager.UninstallAsync(identity, CancellationToken.None);

            result.Succeeded.Should().BeFalse("没装过的版本不能报成功（那会让用户以为删掉了）");
            result.Error!.Code.Code.Should().Be("pkg.uninstall.notFound");
        }
        finally
        {
            await CleanupAsync(root, composition, registry);
        }
    }

    [Fact(DisplayName = "卸载：目录被占用 → 如实失败，且不留下孤儿索引")]
    public async Task Uninstall_LockedDirectory_FailsWithoutDroppingEntry()
    {
        // Linux 允许删除被打开的文件，这条只能在 Windows 上验（占用语义不同，不是代码差异）。
        if (!OperatingSystem.IsWindows())
            return;

        var (composition, registry, root) = Build();
        try
        {
            var flag = new ModuleFlag("php");
            var versions = await composition.Manager.FetchVersionsAsync(flag, composition.Platform, CancellationToken.None);
            var install = await composition.Manager.InstallAsync(
                versions.First(v => v.Version == Version), flag, composition.Platform, null, CancellationToken.None);
            install.Succeeded.Should().BeTrue($"前置安装必须成功：{install.Error}");

            var entry = (await composition.Manager.ListAsync(flag, CancellationToken.None)).Single();

            // 打开一个文件并独占句柄：Windows 上目录删不掉（服务还在跑 / 编辑器开着就是这个形态）。
            var locked = Directory.EnumerateFiles(entry.ExtractDir, "*", SearchOption.AllDirectories).First();
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = await composition.Manager.UninstallAsync(entry.Identity, CancellationToken.None);

                result.Succeeded.Should().BeFalse("删不掉就要报失败，不能假装卸载成功");
                result.Error!.Code.Code.Should().Be("pkg.uninstall.deleteFailed");
            }

            (await composition.Manager.ListAsync(flag, CancellationToken.None))
                .Should().ContainSingle("删除失败时索引必须留着——否则目录成了没人认领的孤儿");
        }
        finally
        {
            await CleanupAsync(root, composition, registry);
        }
    }
}
