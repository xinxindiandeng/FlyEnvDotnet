using System.Globalization;
using FlyEnv.Application.Notifications;
using FlyEnv.Core.Events;
using FlyEnv.Core.ModuleContracts;
using FlyEnv.Core.Notifications;
using FlyEnv.Core.PackageContracts;

namespace FlyEnv.FlowTests;

/// <summary>
/// 全流程②：下载完成 → 本地通知 → 解压到配置（模块）目录。
///
/// 通知走两条独立通道，两条都要断言：
/// ① 事件（UI 弹提示）——异步投递，必须等待而不是"发完就断"；
/// ② JSONL 落盘（跨重启可查、无 UI 场景可验收）——直接读文件。
/// 解压断言的是"拍平后的真实文件位置"，不是"解压函数返回成功"。
/// </summary>
public class DownloadFlowTests
{
    private static readonly ModuleFlag Module = new("hbdload");

    [Fact(DisplayName = "安装完成：广播 UserNotified + 落盘通知 + 解压到 modules/<模块>/<版本>（wrapper 已拍平）")]
    public async Task Install_EmitsLocalNotification_AndExtractsIntoModulesDir()
    {
        await using var fx = new FlowWorkspace();
        fx.WriteProfile(Module);
        await fx.LoadProfilesAsync(CancellationToken.None);

        var zip = FlowWorkspace.BuildFixtureZip("1.2.3");
        await using var server = new MiniHttpServer(zip);
        fx.RegisterVersion(Module, "1.2.3", server.Url("/hb-1.2.3.zip"));

        var notifications = new List<UserNotified>();
        using var sub = fx.Events.Subscribe<UserNotified>((e, _) =>
        {
            lock (notifications) { notifications.Add(e); }
            return Task.CompletedTask;
        });

        var result = await fx.InstallAsync(Module, "1.2.3", null, CancellationToken.None);
        result.Succeeded.Should().BeTrue(result.Error);

        // ① 事件通知：等异步投递落地（事件总线是通道异步消费，不是同步回调）。
        var notified = await FlowWorkspace.WaitUntilAsync(() =>
        {
            lock (notifications) { return notifications.Count > 0; }
        });
        notified.Should().BeTrue("安装结果必须产生本地通知（事件通道）");

        UserNotified evt;
        lock (notifications) { evt = notifications.Single(); }
        evt.Level.Should().Be(NotificationLevel.Success);
        evt.Flag.Should().Be(Module);
        evt.Key.Should().Be("pkg.installed:hbdload:1.2.3");
        evt.Message.Should().Contain("1.2.3").And.Contain("已解压到");

        // ② 落盘通知：一行一条 JSON，重开进程也能查到"装过什么"。
        var persisted = UserNotifier.ReadAll(fx.Paths);
        persisted.Should().ContainSingle();
        persisted[0].Key.Should().Be("pkg.installed:hbdload:1.2.3");
        persisted[0].Level.Should().Be(NotificationLevel.Success);

        // ③ 解压落位：文件在 modules/<模块>/<版本>/ 下，且 wrapper 目录已被拍平。
        var extractDir = fx.ExtractDir(Module, "1.2.3");
        Directory.Exists(extractDir).Should().BeTrue();
        File.Exists(Path.Combine(extractDir, Path.GetFileName(FlowWorkspace.FixtureBinaryPath)))
            .Should().BeTrue("解压应把 wrapper 目录拍平，可执行文件直接落在版本根");

        Directory.Exists(Path.Combine(extractDir, "hb-1.2.3"))
            .Should().BeFalse("wrapper 目录不应残留（拍平后的布局才是模块根）");

        // ④ 下载产物留在 downloads 目录（重装/差分更新要用）。
        Directory.GetFiles(fx.Paths.DownloadsDir, "*.zip").Should().NotBeEmpty();
    }

    [Fact(DisplayName = "安装失败：广播 Error 级通知 + 索引落 Failed，不产生假的成功记录")]
    public async Task Install_Failure_EmitsErrorNotification_AndMarksFailed()
    {
        await using var fx = new FlowWorkspace();
        fx.WriteProfile(Module);
        await fx.LoadProfilesAsync(CancellationToken.None);

        // 端口 1 上没有服务：连接必然被拒 → 下载失败（不需要造一个会 404 的服务端）。
        fx.RegisterVersion(Module, "9.9.9", "http://127.0.0.1:1/hb-9.9.9.zip");

        var notifications = new List<UserNotified>();
        using var sub = fx.Events.Subscribe<UserNotified>((e, _) =>
        {
            lock (notifications) { notifications.Add(e); }
            return Task.CompletedTask;
        });

        var result = await fx.InstallAsync(Module, "9.9.9", null, CancellationToken.None);
        result.Succeeded.Should().BeFalse();
        result.Error.Should().NotBeNullOrWhiteSpace();

        var notified = await FlowWorkspace.WaitUntilAsync(() =>
        {
            lock (notifications) { return notifications.Count > 0; }
        });
        notified.Should().BeTrue("安装结果必须产生本地通知（事件通道）");

        UserNotified evt;
        lock (notifications) { evt = notifications.Single(); }
        evt.Level.Should().Be(NotificationLevel.Error);
        evt.Key.Should().Be("pkg.failed:hbdload:9.9.9");

        // 索引必须是 Failed 而不是 Installed：否则 UI 会显示"已安装"但目录是空的。
        var entries = await fx.Packages.Manager.ListAsync(Module, CancellationToken.None);
        entries.Should().ContainSingle().Which.State.Should().Be(PackageState.Failed);
        Directory.Exists(fx.ExtractDir(Module, "9.9.9")).Should().BeFalse();
    }

    [Fact(DisplayName = "通知落盘：多条追加、坏行跳过（单行损坏不毁掉整份通知历史）")]
    public async Task NotificationLog_AppendsAndSkipsBadLines()
    {
        await using var fx = new FlowWorkspace();

        for (var i = 0; i < 3; i++)
        {
            await fx.Notifier.NotifyAsync(new UserNotification
            {
                Level = NotificationLevel.Info,
                Title = "t" + i.ToString(CultureInfo.InvariantCulture),
                Message = "m",
                Key = "k" + i.ToString(CultureInfo.InvariantCulture),
            }, CancellationToken.None);
        }

        // 人为插入一行坏数据（模拟断电截断/手工编辑）。
        await File.AppendAllTextAsync(UserNotifier.LogPath(fx.Paths), "{not-json}\n");

        var all = UserNotifier.ReadAll(fx.Paths);
        all.Should().HaveCount(3, "坏行应被跳过，而不是让整份读取失败");
        all.Select(n => n.Key).Should().Equal("k0", "k1", "k2");
    }
}
